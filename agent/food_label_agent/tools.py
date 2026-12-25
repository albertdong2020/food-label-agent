"""连接 .NET 的 MCP server。agent 能做的事，就是这里能调用的工具，没有别的。"""

import json

from mcp import Client


class ToolError(Exception):
    """工具拒绝了请求，或者 server 出错。"""


class McpTools:
    def __init__(self, url="http://localhost:5190/mcp"):
        self._url = url

    async def call(self, name, **arguments):
        """调用一个工具，返回解析好的 JSON。**arguments 把 a=1, b=2 收成一个 dict。"""
        # async with 相当于 C# 的 await using：用完自动断开。server 不记会话，所以每次重新连接也没问题。
        try:
            async with Client(self._url) as client:
                result = await client.call_tool(name, arguments)
        except Exception as error:
            raise ToolError(f"{name}: 连不上 MCP server（{self._url}），请先启动它") from error
        text = "".join(c.text for c in result.content if c.type == "text")
        if result.is_error:
            raise ToolError(f"{name}: {text}")
        return json.loads(text)
