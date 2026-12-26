"""真正的 HTTP 服务，只有模型是假的。由 .NET 的 AgentServiceTests 启动：
    python -m tests.fake_service <端口> <MCP 网址> <进度文件> <每次回答要几秒>
"""

import contextlib
import sys

from food_label_agent.service import create_app, serve
from food_label_agent.tools import McpTools
from tests.fakes import FakeClient, soup_08_model


@contextlib.asynccontextmanager
async def open_client():
    yield FakeClient(soup_08_model(), delay=float(sys.argv[4]))


if __name__ == "__main__":
    serve(create_app(open_client, lambda run_id: McpTools(sys.argv[2], run_id), data=sys.argv[3]), int(sys.argv[1]))
