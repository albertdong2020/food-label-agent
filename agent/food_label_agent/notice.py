"""读一封配方变更通知。模型只抄原话，核对和换算由 .NET 的 check_notice 做，最后由人确认。

网站和 eval 都用这个函数，保证测的就是真正的做法。
"""

from . import prompts
from .answers import NoticeReading


async def read_notice(tools, model, text):
    """返回给人确认的表单。"""
    reading = await model.ask(prompts.NOTICE, {"message": text}, NoticeReading)
    return await tools.call("check_notice", notice=text, reading=reading.model_dump())
