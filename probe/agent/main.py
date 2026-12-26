"""第 7a 步的部署试验：Python 容器。试完就删，不是正式的服务。

/status  不调用模型：什么时候启动、用了多少内存
/check   调用一次 gpt-large、一次 MCP 工具，再看环境变量和 /home
"""

import contextlib
import os
from datetime import datetime, timezone
from pathlib import Path

import uvicorn
from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from langgraph.checkpoint.sqlite.aio import AsyncSqliteSaver
from starlette.applications import Starlette
from starlette.responses import JSONResponse
from starlette.routing import Route

from food_label_agent.change import build_change_graph
from food_label_agent.model import AzureModel, Budget, create_client
from food_label_agent.tools import McpTools

STARTED_AT = datetime.now(timezone.utc).isoformat()


def memory_mb():
    pages = int(Path("/proc/self/statm").read_text().split()[1])
    return pages * os.sysconf("SC_PAGE_SIZE") // 1_000_000


def short(error):
    return f"{type(error).__name__}: {error}"[:900]


def can_write(folder):
    """试着写一个小文件，再删掉。"""
    file = Path(folder) / "probe-write-test.txt"
    try:
        file.write_text("test")
        file.unlink()
        return True
    except OSError:
        return False


@contextlib.asynccontextmanager
async def lifespan(app):
    # yield 之前在启动时运行，之后在关闭时运行。
    # 建好真正的流程，但不运行，这样内存的数字才接近正式的程序。进度文件放容器自己的磁盘，不放 /home。
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT", "https://not-configured.invalid")
    async with (
        DefaultAzureCredential() as credential,
        AsyncSqliteSaver.from_conn_string("/tmp/checkpoints.db") as checkpointer,
    ):
        client = create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))
        app.state.client = client
        app.state.graph = build_change_graph(McpTools(), AzureModel(client, "gpt-large", Budget()), checkpointer)
        yield


async def status(request):
    return JSONResponse({"startedAt": STARTED_AT, "memoryMb": memory_mb()})


async def check(request):
    try:
        answer = await request.app.state.client.responses.create(
            model="gpt-large", input="Reply with the word OK.", reasoning={"effort": "low"}, max_output_tokens=200, store=False)
        model = "ok" if answer.output_text else "没有回答"
    except Exception as error:  # 试验要看到任何一种失败
        model = short(error)

    try:
        mcp = "ok" if (await McpTools().call("ping"))["ok"] else "回答不对"
    except Exception as error:
        mcp = f"{short(error)} <- {short(error.__cause__)}"

    marker = request.query_params.get("marker", "")
    return JSONResponse({
        "model": model,
        "mcp": mcp,
        # 只返回名称，不返回值。
        "environmentNames": sorted(os.environ),
        "leakedNames": sorted(name for name, value in os.environ.items() if marker and marker in value),
        "home": {
            "exists": Path("/home").is_dir(),
            "canWrite": can_write("/home"),
            "seesWebsiteFiles": Path("/home/site/wwwroot").is_dir(),
            "canWriteWebsiteFiles": can_write("/home/site/wwwroot"),
        },
    })


app = Starlette(routes=[Route("/status", status), Route("/check", check)], lifespan=lifespan)

if __name__ == "__main__":
    # 只听 127.0.0.1：两个容器共用网络，.NET 连得到，外面连不到。
    uvicorn.run(app, host="127.0.0.1", port=8000)
