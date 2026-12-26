"""7c 的 HTTP 服务：一步步报告、停下和继续、上限、断线。模型和工具是假的，其余是真的。"""

import asyncio
import contextlib
import json
import re
import socket
import time
import uuid

import httpx
import pytest
import uvicorn
from openai import BadRequestError

from food_label_agent import answers, service
from food_label_agent.change import load_change
from food_label_agent.tools import ToolError
from evals.scoring import ROOT
from tests.fakes import FakeClient, FakeModel, FakeTools, soup_08_model

CHANGE = load_change(ROOT / "data" / "changes" / "demo" / "soup-08-sodium.json")


def body(run_id, is_continue=False, calls=20, tokens=30_000, seconds=60):
    return {"runId": run_id, "change": CHANGE, "continue": is_continue, "limit": {"maxCalls": calls, "maxTokens": tokens, "maxSeconds": seconds}}


class Site:
    def __init__(self, tmp_path, model=None, delay=0):
        self.client, self.tools = FakeClient(model or soup_08_model(), delay), FakeTools("changes/soup-08-sodium")
        self.run_ids, self.id = [], str(uuid.uuid4())

        @contextlib.asynccontextmanager
        async def open_client():
            yield self.client

        def tools_for(run_id):
            self.run_ids.append(run_id)
            return self.tools

        self.app = service.create_app(open_client, tools_for, data=tmp_path / "service.db")

    async def post(self, **options):
        """返回（全部的 step，最后一行）。"""
        response = await self.http.post("/runs", json=body(self.id, **options))
        assert response.status_code == 200, response.text
        *steps, end = [json.loads(line) for line in response.text.splitlines()]
        assert end["type"] == "end" and all(s["type"] == "step" for s in steps)
        return steps, end

    async def threads(self):
        return {c.config["configurable"]["thread_id"] async for c in self.app.state.runner._saver.alist(None)}


@contextlib.asynccontextmanager
async def running(site):
    async with site.app.router.lifespan_context(site.app), httpx.AsyncClient(transport=httpx.ASGITransport(site.app), base_url="http://x") as http:
        site.http = http
        yield site


async def test_a_run_reports_each_step_waits_and_finishes(tmp_path):
    async with running(Site(tmp_path)) as site:
        steps, end = await site.post()
        assert (end["result"], len(end["report"]["issues"]), len(site.tools.proposals)) == ("Waiting", 5, 4)
        assert end["tokens"] == 100 * site.client.started == sum(s["tokens"] or 0 for s in steps)
        assert set(site.run_ids) == {site.id}
        # 停下时就要有官方原文和版本，人才能决定。
        cited = {c["reference"] for i in end["report"]["issues"] for c in i["citations"]}
        assert cited and set(end["report"]["sources"]) == cited

        assert {s["by"] for s in steps} == {"model", "code"}
        found = next(s for s in steps if s["text"] == service.MODEL_STEPS["Claims"])
        assert found["input"]["texts"] and found["output"]["claims"]  # 模型看到了什么、答了什么

        site.tools.decide("Approved")
        steps, end = await site.post(is_continue=True, calls=0, tokens=0)  # 没有拒绝原因，不用模型
        assert (end["result"], end["tokens"]) == ("Finished", 0)
        assert {f["status"] for f in end["report"]["fixes"] if f["proposal_id"]} == {"Approved"}
        assert await site.threads() == set()


async def test_a_rejected_draft_is_written_again_after_a_restart_of_the_program(tmp_path):
    async with running(Site(tmp_path)) as site:
        await site.post()
        run_id, tools = site.id, site.tools
    tools.decide("Rejected", "Too short")

    again = Site(tmp_path)  # 进度文件还在
    again.id, again.tools = run_id, tools
    async with running(again):
        _, end = await again.post(is_continue=True, calls=10, tokens=10_000)
        assert end["result"] == "Waiting"
        rewritten = [p for p in tools.proposals.values() if p["status"] == "Pending"]
        assert rewritten and all("Bon appétit" in p["arguments"]["newValue"] for p in rewritten)


async def test_lost_progress_is_reported_without_asking_the_model(tmp_path):
    async with running(Site(tmp_path)) as site:
        steps, end = await site.post(is_continue=True)
        assert (steps, end["result"], end["tokens"], site.client.started, site.tools.calls) == ([], "ProgressLost", 0, 0, [])


async def test_old_progress_is_removed(tmp_path, monkeypatch):
    async with running(Site(tmp_path)) as site:
        await site.post()
        old, site.id = site.id, str(uuid.uuid4())
        assert await site.threads() == {old}
        monkeypatch.setattr(service, "KEEP_SECONDS", -1)
        await site.post(is_continue=True)
        assert await site.threads() == set()


async def test_old_progress_is_removed_when_nobody_uses_the_site(tmp_path, monkeypatch):
    monkeypatch.setattr(service, "CLEAN_SECONDS", 0.05)
    async with running(Site(tmp_path)) as site:
        await site.post()
        await asyncio.sleep(0.3)
        assert await site.threads() == {site.id}  # 还没有过期的不能删
        monkeypatch.setattr(service, "KEEP_SECONDS", -1)
        await asyncio.sleep(0.3)
        assert await site.threads() == set()


@pytest.mark.parametrize("limit", [{"calls": 2}, {"tokens": 200}])
async def test_stops_at_the_limit(tmp_path, limit):
    async with running(Site(tmp_path)) as site:
        _, end = await site.post(**limit)
        assert end["result"] == "LimitReached" and end["report"] is None
        assert site.client.started <= 4  # token 上限：三个分支同时跑，会稍微超出
        assert await site.threads() == set()


async def test_stops_when_time_is_up_and_admits_unknown_usage(tmp_path):
    async with running(Site(tmp_path, delay=30)) as site:
        started = time.monotonic()
        _, end = await site.post(seconds=1)
        assert (end["result"], end["tokens"]) == ("TimedOut", None)
        assert 1 <= time.monotonic() - started < 2.5


async def test_errors_are_not_shown(tmp_path):
    def broken(data):
        raise RuntimeError("secret details")

    async with running(Site(tmp_path, FakeModel(Claims=broken, Mentions=answers.Mentions(mentions=[]), Statements=answers.Statements(statements=[])))) as site:
        response = await site.http.post("/runs", json=body(site.id))
        assert json.loads(response.text.splitlines()[-1]) == {"type": "end", "result": "Failed", "tokens": None, "report": None}
        assert "secret" not in response.text

        async def refuse(name, **_):
            raise ToolError("This run does not exist or has ended.")
        site.tools.call = refuse  # .NET 已经不承认这次运行
        _, end = await site.post()
        assert (end["result"], end["tokens"]) == ("Failed", 0)


@pytest.mark.parametrize("code, message, result", [
    ("content_filter", "x", "Filtered"), (None, "The response was filtered due to Azure OpenAI's content management policy.", "Filtered"), ("bad_schema", "x", "Failed")])
async def test_a_blocked_text_is_reported_as_such(tmp_path, code, message, result):
    def blocked(data):
        raise BadRequestError(message, response=httpx.Response(400, request=httpx.Request("POST", "http://x")), body={"code": code})

    async with running(Site(tmp_path, FakeModel(Claims=blocked, Mentions=answers.Mentions(mentions=[]), Statements=answers.Statements(statements=[])))) as site:
        _, end = await site.post()
        assert (end["result"], end["report"]) == (result, None)


@pytest.mark.parametrize("wrong", [
    {"runId": "x"}, {"runId": None}, {"extra": 1}, {"continue": None}, {"limit": {"maxCalls": 1}}, {"limit": {"maxCalls": -1, "maxTokens": 1, "maxSeconds": 1}},
    {"change": CHANGE | {"id": "../x"}}, {"change": CHANGE | {"note": "x"}}, {"change": CHANGE | {"changes": []}}])
async def test_wrong_requests_start_nothing(tmp_path, wrong):
    async with running(Site(tmp_path)) as site:
        response = await site.http.post("/runs", json=body(site.id) | wrong)
        assert response.status_code == 400 and response.json()["problem"]
        assert site.run_ids == []


async def test_stops_when_the_connection_is_closed(tmp_path):
    """真的打开端口：断线只有这样才测得到。"""
    site = Site(tmp_path, delay=1)
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        port = s.getsockname()[1]
    server = uvicorn.Server(uvicorn.Config(site.app, host="127.0.0.1", port=port, log_level="warning"))
    serving = asyncio.create_task(server.serve())
    while not server.started:
        await asyncio.sleep(0.02)
    async with httpx.AsyncClient(timeout=10, trust_env=False) as http:
        async with http.stream("POST", f"http://127.0.0.1:{port}/runs", json=body(site.id)) as response:
            await anext(response.aiter_lines())  # 第一步马上就送到，不等全部做完
            while not site.client.started:
                await asyncio.sleep(0.02)
        started = site.client.started
        await asyncio.sleep(2.5)  # 没有停的话，这时已经调用下一次了
        assert site.client.started == started
        assert site.tools.proposals == {} and await site.threads() == set()
    server.should_exit = True
    await serving


def test_every_step_has_an_english_text():
    asked = {n for n, t in vars(answers).items() if isinstance(t, type) and issubclass(t, answers.BaseModel) and t.__module__ == answers.__name__}
    assert set(service.MODEL_STEPS) <= asked
    source = "".join((ROOT / "agent" / "food_label_agent" / f).read_text(encoding="utf-8") for f in ("change.py", "approval.py", "graph.py"))
    used = set(re.findall(r"model\.ask\(prompts\.\w+, .*?\}?, (\w+)\)", source, re.S)) - {"Differences"}  # 只有流程 A 用
    tools = set(re.findall(r'tools\.call\(\s*"(\w+)"', source)) - {"check_label_rules", "check_allergen_sources"}
    assert used <= set(service.MODEL_STEPS) and len(used) >= 6
    assert tools <= set(service.CODE_STEPS) and len(tools) >= 7
    assert all(t.isascii() for t in [*service.MODEL_STEPS.values(), *service.CODE_STEPS.values()])


async def test_reads_a_notice(tmp_path):
    def notice(**limit):
        return {"text": "In the Garden vegetable soup, sodium goes from 120 mg to 380 mg per serving.",
                "limit": {"maxCalls": 1, "maxTokens": 5000, "maxSeconds": 10} | limit}

    async with running(Site(tmp_path)) as site:
        answer = (await site.http.post("/notices", json=notice())).json()
        assert answer == {"form": {"isNotice": True, "text": notice()["text"]}, "tokens": 100}
        assert site.run_ids == [None]  # 读通知不属于任何一次运行

        assert (await site.http.post("/notices", json=notice(maxCalls=0))).json() == {"form": None, "tokens": 0}
        site.client.delay = 30
        assert (await site.http.post("/notices", json=notice(maxSeconds=0.5))).json() == {"form": None, "tokens": None}
        for wrong in ({"text": ""}, {"text": "x" * 1501}, {"extra": 1}):
            response = await site.http.post("/notices", json=notice() | wrong)
            assert response.status_code == 400 and "sodium" not in response.text
