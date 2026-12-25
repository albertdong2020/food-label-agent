import pytest

from food_label_agent.tools import McpTools, ToolError


async def test_clear_message_when_the_server_is_not_running():
    with pytest.raises(ToolError, match="请先启动"):
        await McpTools("http://127.0.0.1:9/mcp").call("list_products")
