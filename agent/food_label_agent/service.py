"""给 .NET 用的 HTTP 服务：运行流程 B，做完一步就报告一步。

    python -m food_label_agent.service

POST /notices 读一封变更通知，返回表单。
POST /runs 开始或继续一次运行。回答是一行一个 JSON：先是很多行 step，最后一行 end。
.NET 断开连接，这里就停下，不再调用模型。限额和批准都由 .NET 管；这里只执行它给的上限。
"""

import asyncio
import contextlib
import json
import logging
import os
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import uvicorn
from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from langgraph.checkpoint.sqlite.aio import AsyncSqliteSaver
from langgraph.types import Command
from openai import BadRequestError
from pydantic import BaseModel, ConfigDict, Field, ValidationError
from starlette.applications import Starlette
from starlette.responses import JSONResponse, StreamingResponse
from starlette.routing import Route

from .change import build_change_graph, make_report
from .model import AzureModel, Budget, BudgetExceeded, create_client
from .notice import read_notice
from .tools import McpTools

log = logging.getLogger("food_label_agent.service")
DATA = Path(__file__).parent.parent / ".data" / "service.db"
STARTED_AT = datetime.now(timezone.utc).isoformat()
KEEP_SECONDS = 2 * 60 * 60  # 和 .NET 保留访客的时间相同
CLEAN_SECONDS = 10 * 60  # 多久清理一次。隐私说明写了"约两小时"，所以没有人用时也要清理

# 页面上显示的说明，访客会看到，所以用英语。左边是 answers.py 里的回答类型，或者工具的名称。
MODEL_STEPS = {
    "Mentions": "Checked which unlinked pages really mention this product",
    "Claims": "Looked for nutrition claims in the texts",
    "EvidenceStep": "Looked for an official source for a claim",
    "Allergens": "Looked for allergens in the new ingredient list",
    "Statements": "Looked for statements that are no longer true",
    "Draft": "Wrote a new text",
    "StyledText": "Adjusted a text to the company rules",
    "RuleSuggestion": "Checked whether a rejection reason is a lasting rule",
}
CODE_STEPS = {
    "check_change": "Calculated the label rules before and after the change",
    "get_product_content": "Read the product and its linked content",
    "find_mentions": "Listed unlinked pages that might mention this product",
    "search_regulations": "Searched the official sources",
    "get_company_rules": "Read the confirmed company rules",
    "propose_change": "Checked a draft and sent it for approval",
    "get_proposal": "Read your decision",
    "propose_company_rule": "Suggested a company rule",
    "get_source_versions": "Read the dates of the official sources",
}


class Input(BaseModel):
    # 多了、少了或写错了字段都拒绝，免得两边悄悄对不上。
    model_config = ConfigDict(extra="forbid")


class Change(Input):
    id: str = Field(pattern=r"^[a-z0-9-]+$")
    product: str = Field(min_length=1)
    reason: str = Field(min_length=1)
    changes: dict[str, Any]  # 数值由 .NET 的 check_change 再检查一次


class Limit(Input):
    max_calls: int = Field(alias="maxCalls", ge=0)
    max_tokens: int = Field(alias="maxTokens", ge=0)
    max_seconds: float = Field(alias="maxSeconds", gt=0)


class Task(Input):
    run_id: uuid.UUID = Field(alias="runId")
    change: Change
    is_continue: bool = Field(alias="continue")
    limit: Limit


class Notice(Input):
    text: str = Field(min_length=1, max_length=1500)
    limit: Limit


def is_filtered(error):
    """Azure 的内容过滤拦下了。正常的话也可能被拦，所以要单独说明。"""
    return isinstance(error, BadRequestError) and (error.code == "content_filter" or "content management policy" in str(error))


class RecordingTools:
    """照常调用工具，另外报告一步。"""

    def __init__(self, tools, on_step):
        self._tools, self._on_step = tools, on_step

    async def call(self, name, **arguments):
        result = await self._tools.call(name, **arguments)
        self._on_step({"by": "code", "text": CODE_STEPS.get(name, name), "tokens": None, "input": arguments, "output": result})
        return result


class Runner:
    """tools_for(run_id) 返回这次运行用的工具。测试时换成假的。"""

    def __init__(self, client, deployment, tools_for, checkpointer):
        self._client, self._deployment, self._tools_for, self._saver = client, deployment, tools_for, checkpointer
        self._waiting = {}  # 正在等批准的运行 → 什么时候停下的

    async def run(self, task, on_step):
        """返回最后一行。不会抛出异常，除非被取消。"""
        await self._remove_old()
        run_id, budget = str(task.run_id), Budget(task.limit.max_calls, task.limit.max_tokens)
        self._waiting.pop(run_id, None)
        result, report = "Failed", None
        try:
            async with asyncio.timeout(task.limit.max_seconds) as timeout:
                result, report = await self._run_graph(task, run_id, budget, on_step)
        except BudgetExceeded:
            result = "LimitReached"
        except Exception as error:
            if timeout.expired():
                result = "TimedOut"
            elif is_filtered(error):
                result = "Filtered"
            else:
                log.exception("运行 %s 出错", run_id)
        finally:  # 被取消时也会走到这里
            if result == "Waiting":
                self._waiting[run_id] = time.monotonic()
            else:
                await self._saver.adelete_thread(run_id)
        # 有一次调用没拿到用量（出错、中途取消），就不知道真正用了多少。这时 .NET 不退预扣的 token。
        return {"type": "end", "result": result, "tokens": budget.tokens if budget.complete else None, "report": report}

    async def read_notice(self, notice):
        """form 是 None 就是没有读成，访客可以自己填。"""
        budget, form = Budget(notice.limit.max_calls, notice.limit.max_tokens), None
        try:
            async with asyncio.timeout(notice.limit.max_seconds):
                form = await read_notice(self._tools_for(None), AzureModel(self._client, self._deployment, budget), notice.text)
        except Exception as error:  # 只记种类：错误的内容里可能有访客写的文字
            log.error("读通知出错：%s", type(error).__name__)
        return {"form": form, "tokens": budget.tokens if budget.complete else None}

    async def _run_graph(self, task, run_id, budget, on_step):
        def on_answer(name, data, answer, tokens):
            on_step({"by": "model", "text": MODEL_STEPS.get(name, name), "tokens": tokens, "input": data, "output": answer.model_dump()})

        tools = self._tools_for(run_id)
        graph = build_change_graph(RecordingTools(tools, on_step), AzureModel(self._client, self._deployment, budget, on_answer), self._saver)
        config = {"configurable": {"thread_id": run_id}, "recursion_limit": 100}
        if task.is_continue:
            if not (await graph.aget_state(config)).interrupts:
                return "ProgressLost", None  # 重启过，或者放得太久
            start = Command(resume=True)
        else:
            start = {"change": task.change.model_dump(), "submit": True, "issues": []}

        state = await graph.ainvoke(start, config)
        # 停下等批准时也给报告：人要先看到问题和原文，才能决定。
        report = state.get("report") or make_report(state)
        references = sorted({c["reference"] for i in report["issues"] for c in i["citations"]})
        versions = await tools.call("get_source_versions", references=references) if references else []
        report = report | {"sources": {v["reference"]: v["summary"] for v in versions}}
        return "Waiting" if state.get("__interrupt__") else "Finished", report

    async def _remove_old(self):
        for run_id in [r for r, at in self._waiting.items() if time.monotonic() - at > KEEP_SECONDS]:
            self._waiting.pop(run_id, None)  # 定时清理和新的运行可能同时走到这里
            await self._saver.adelete_thread(run_id)

    async def clean_forever(self):
        """每隔一段时间删掉过期的进度。出错只记下来，下次再试。"""
        while True:
            await asyncio.sleep(CLEAN_SECONDS)
            try:
                await self._remove_old()
            except Exception:
                log.exception("清理过期的进度时出错")


async def stream(runner, task):
    """一边运行，一边把每一步送出去。"""
    steps = asyncio.Queue()
    work = asyncio.create_task(runner.run(task, lambda step: steps.put_nowait({"type": "step"} | step)))
    work.add_done_callback(lambda _: steps.put_nowait(None))
    try:
        while (step := await steps.get()) is not None:
            yield json.dumps(step, ensure_ascii=False) + "\n"
        yield json.dumps(work.result(), ensure_ascii=False) + "\n"
    finally:
        work.cancel()  # .NET 断开时，starlette 会取消这个函数。已经做完的，取消没有作用。


async def start(request):
    task = Task.model_validate_json(await request.body())
    return StreamingResponse(stream(request.app.state.runner, task), media_type="application/x-ndjson")


async def read(request):
    return JSONResponse(await request.app.state.runner.read_notice(Notice.model_validate_json(await request.body())))


async def wrong_request(request, error):
    # 不把收到的内容写回去。
    return JSONResponse({"problem": [{"at": e["loc"], "type": e["type"]} for e in error.errors()]}, status_code=400)


async def health(request):
    return JSONResponse({"startedAt": STARTED_AT})


def create_app(open_client, tools_for, deployment="gpt-large", data=DATA):
    """open_client 是 async context manager，打开模型的 client。"""

    @contextlib.asynccontextmanager
    async def lifespan(app):
        Path(data).parent.mkdir(parents=True, exist_ok=True)
        async with open_client() as client, AsyncSqliteSaver.from_conn_string(str(data)) as checkpointer:
            app.state.runner = Runner(client, deployment, tools_for, checkpointer)
            cleaning = asyncio.create_task(app.state.runner.clean_forever())
            try:
                yield
            finally:
                cleaning.cancel()  # 数据库关闭之前先停下

    return Starlette(routes=[Route("/runs", start, methods=["POST"]), Route("/notices", read, methods=["POST"]), Route("/health", health)],
                     exception_handlers={ValidationError: wrong_request}, lifespan=lifespan)


def serve(app, port):
    # 只听 127.0.0.1：线上两个容器共用网络，.NET 连得到，外面连不到。
    uvicorn.run(app, host="127.0.0.1", port=port, access_log=False, timeout_graceful_shutdown=5)


def main():
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        raise SystemExit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    mcp_url = os.environ.get("MCP_URL", "http://127.0.0.1:5190/mcp")

    @contextlib.asynccontextmanager
    async def open_client():
        async with DefaultAzureCredential() as credential:
            yield create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))

    logging.basicConfig(level=logging.WARNING)
    serve(create_app(open_client, lambda run_id: McpTools(mcp_url, run_id), data=os.environ.get("AGENT_DATA", DATA)),
          int(os.environ.get("AGENT_PORT", "8000")))


if __name__ == "__main__":
    main()
