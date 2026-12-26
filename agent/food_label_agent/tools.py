"""连接 .NET 的 MCP server。agent 能做的事，就是这里能调用的工具，没有别的。"""

import json

from mcp import Client
from mcp.client.streamable_http import streamable_http_client
from mcp.shared._httpx_utils import create_mcp_http_client


class ToolError(Exception):
    """工具拒绝了请求，或者 server 出错。"""


class McpTools:
    """run_id 是 .NET 给的运行编号，放在请求头里，模型看不到。命令行不用给。"""

    def __init__(self, url="http://localhost:5190/mcp", run_id=None):
        self._url, self._headers = url, {"X-Run-Id": run_id} if run_id else {}

    async def call(self, name, **arguments):
        """调用一个工具，返回解析好的 JSON。**arguments 把 a=1, b=2 收成一个 dict。"""
        # async with 相当于 C# 的 await using：用完自动断开。server 不记会话，所以每次重新连接也没问题。
        try:
            async with (
                create_mcp_http_client(headers=self._headers) as http,
                Client(streamable_http_client(self._url, http_client=http)) as client,
            ):
                result = await client.call_tool(name, arguments)
        except Exception as error:
            raise ToolError(f"{name}: 连不上 MCP server（{self._url}），请先启动它") from error
        text = "".join(c.text for c in result.content if c.type == "text")
        if result.is_error:
            raise ToolError(f"{name}: {text}")
        return json.loads(text)
