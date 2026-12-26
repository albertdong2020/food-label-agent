"""调用 Azure OpenAI，并且限制用量。"""

import json

from openai import AsyncOpenAI

from .prompts import COMMON

MAX_OUTPUT_TOKENS = 4000


class BudgetExceeded(Exception):
    """超过上限，整次运行停下。"""


class Budget:
    """上限由代码检查，见 docs/05-agent-design.md 第 6 节。"""

    def __init__(self, max_calls=20, max_tokens=600_000):
        self.max_calls, self.max_tokens = max_calls, max_tokens
        self.calls = self.input_tokens = self.output_tokens = 0
        self._unknown = 0  # 发出去了、还不知道用量的调用

    @property
    def tokens(self):
        return self.input_tokens + self.output_tokens

    @property
    def complete(self):
        """tokens 是不是全部用量。调用出错或被取消时，拿不到那一次的用量。"""
        return self._unknown == 0

    def start_product(self):
        """调用次数按产品算，token 按整次运行算。"""
        self.calls = 0

    def before_call(self):
        if self.calls >= self.max_calls:
            raise BudgetExceeded(f"这个产品已经调用模型 {self.calls} 次，到了上限")
        if self.tokens >= self.max_tokens:
            raise BudgetExceeded(f"已经用了 {self.tokens} token，到了上限")
        self.calls += 1
        self._unknown += 1

    def after_call(self, usage):
        self.input_tokens += usage.input_tokens
        self.output_tokens += usage.output_tokens
        self._unknown -= 1


class AzureModel:
    """on_answer 在每次有回答时调用，参数是（回答的类型，发给模型的内容，回答，用了多少 token）。"""

    def __init__(self, client, deployment, budget, on_answer=None):
        self._client, self._deployment, self.budget, self._on_answer = client, deployment, budget, on_answer

    async def ask(self, instructions, data, answer_type):
        """问一次。answer_type 是 answers.py 里的一个 class，回答一定符合它的格式，否则报错。"""
        self.budget.before_call()
        response = await self._client.responses.parse(
            model=self._deployment,
            instructions=f"{COMMON}\n\n{instructions}",
            input=json.dumps(data, ensure_ascii=False),
            text_format=answer_type,
            reasoning={"effort": "low"},
            max_output_tokens=MAX_OUTPUT_TOKENS,
            store=False,
        )
        if response.usage:
            self.budget.after_call(response.usage)
        if response.output_parsed is None:
            raise ValueError(f"模型没有给出 {answer_type.__name__}（状态：{response.status}）")
        if self._on_answer:
            tokens = response.usage.input_tokens + response.usage.output_tokens if response.usage else None
            self._on_answer(answer_type.__name__, data, response.output_parsed, tokens)
        return response.output_parsed


def create_client(endpoint, get_token):
    """get_token 每次请求前都会被调用，所以 token 过期也不用管。没有 API key。太忙时（429）自动等一会儿再试。"""
    return AsyncOpenAI(base_url=endpoint.rstrip("/") + "/openai/v1/", api_key=get_token, max_retries=5)
