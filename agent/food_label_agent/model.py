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

    @property
    def tokens(self):
        return self.input_tokens + self.output_tokens

    def start_product(self):
        """调用次数按产品算，token 按整次运行算。"""
        self.calls = 0

    def before_call(self):
        if self.calls >= self.max_calls:
            raise BudgetExceeded(f"这个产品已经调用模型 {self.calls} 次，到了上限")
        if self.tokens >= self.max_tokens:
            raise BudgetExceeded(f"已经用了 {self.tokens} token，到了上限")
        self.calls += 1


class AzureModel:
    def __init__(self, client, deployment, budget):
        self._client, self._deployment, self.budget = client, deployment, budget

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
            self.budget.input_tokens += response.usage.input_tokens
            self.budget.output_tokens += response.usage.output_tokens
        if response.output_parsed is None:
            raise ValueError(f"模型没有给出 {answer_type.__name__}（状态：{response.status}）")
        return response.output_parsed


def create_client(endpoint, get_token):
    """get_token 每次请求前都会被调用，所以 token 过期也不用管。没有 API key。太忙时（429）自动等一会儿再试。"""
    return AsyncOpenAI(base_url=endpoint.rstrip("/") + "/openai/v1/", api_key=get_token, max_retries=5)
