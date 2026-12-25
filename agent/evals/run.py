"""运行 eval。先启动 MCP server，再运行：
    python -m evals.run --only soup-01,bar-01,entree-03     先试 3 个，看用量
    python -m evals.run                                     调整组 24 个
    python -m evals.run --model gpt-mini                    换模型比较
    python -m evals.run --validation                        验证组 16 个，只能跑一次，只显示汇总
"""

import argparse
import asyncio
import json
import os
import sys
import time

from azure.core.exceptions import ClientAuthenticationError
from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from openai import APIConnectionError, APIStatusError

from food_label_agent.graph import build_graph
from food_label_agent.model import AzureModel, Budget, BudgetExceeded, create_client
from food_label_agent.tools import McpTools, ToolError

from .scoring import ROOT, expected_places, load_answers, load_sources, score_product, summarize

RESULTS = ROOT / "eval" / "agent"


class ServiceProblem(Exception):
    """连不上、没登录、没权限、太忙等。这不是模型答错，所以整个停下，不留结果，修好以后可以再跑。"""


def raise_service_problem(error):
    """是服务的问题就停下；400 是这一次请求本身的问题（例如内容过滤），仍算这个产品运行失败。"""
    if isinstance(error, (APIConnectionError, ClientAuthenticationError)) or (isinstance(error, APIStatusError) and error.status_code != 400):
        raise ServiceProblem(f"Azure OpenAI 用不了（{type(error).__name__}）。请检查 AZURE_OPENAI_ENDPOINT、az login 和部署名。{str(error)[:200]}") from error


def review_start(product_id):
    # 不用公司规定，和第 5 阶段一样
    return {"product_id": product_id, "submit": False, "issues": [], "company_rules": []}


async def review_all(products, graph, budget, on_done, make_start=review_start):
    """一个一个地跑。流程 B 也用这个函数，只是开始时传入的内容不同。某个产品出错就记为失败，继续下一个；到了用量上限就整个停下。"""
    for number, product_id in enumerate(products, 1):
        budget.start_product()
        before, started, report, error = budget.tokens, time.monotonic(), None, ""
        try:
            start = make_start(product_id)
            try:
                state = await graph.ainvoke(start, {"recursion_limit": 100})
            except ToolError:  # 可能只是临时断线，再试一次；还不行就整个停下
                state = await graph.ainvoke(start, {"recursion_limit": 100})
            report = state["report"]
        except (BudgetExceeded, ToolError):
            raise
        except Exception as e:  # 模型的错误种类很多，这里要的是记下来，不是处理
            raise_service_problem(e)
            error = f"{type(e).__name__}: {e}"[:300]
        usage = {"calls": budget.calls, "tokens": budget.tokens - before, "seconds": round(time.monotonic() - started, 1)}
        on_done(number, product_id, report, error, usage)


def show(summary, scores, details):
    print()
    for name, value, passed in summary["checks"]:
        print(f"{'通过  ' if passed else '未达标'}  {name}：{value}")
    print("\n类型  找到/应有  误报")
    for kind, (found, expected, wrong) in summary["by_type"].items():
        print(f"{kind}    {found}/{expected}       {wrong}")
    print(f"\n草稿：合格 {summary['drafts'][0]}，两次都不合格 {summary['drafts'][1]}；运行失败的产品 {summary['failed']}")
    if details:
        for s in scores:
            for label, items in (("漏掉", s["missed"]), ("误报", s["wrong"])):
                for item in items:
                    print(f"{label}  {' / '.join(x or '-' for x in item)}")


async def main(args):
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    answers = load_answers()
    group = "validation" if args.validation else "tuning"
    products = [p for p, a in answers.items() if a["group"] == group]
    if args.only:
        wanted = args.only.split(",")
        if set(wanted) - set(products):
            sys.exit(f"不在调整组里：{', '.join(set(wanted) - set(products))}")
        products = wanted

    name = group if not args.only else "trial"
    path = RESULTS / f"{name}-{args.model}{args.label and '-' + args.label}.json"
    if args.validation and list(RESULTS.glob("validation-*.json")):
        sys.exit("验证组已经跑过一次，不能再跑")
    RESULTS.mkdir(parents=True, exist_ok=True)

    all_expected = {place for a in answers.values() for place in expected_places(a)}
    sources, budget = load_sources(), Budget()
    scores, runs = [], []

    def on_done(number, product_id, report, error, usage):
        score = score_product(answers[product_id], report, all_expected, sources)
        scores.append(score)
        # 验证组不留下每个产品的细节，免得照着它改提示词。
        runs.append({"usage": usage} if args.validation else {"score": score, "usage": usage, "error": error, "report": report})
        result = f"找到 {len(score['found'])}/{len(score['expected'])}，误报 {len(score['wrong'])}" if not args.validation else ""
        print(f"{number}/{len(products)} {product_id if not args.validation else ''} {result} {usage['tokens']} token {error if not args.validation else ''}", flush=True)

    async with DefaultAzureCredential() as credential:
        client = create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))
        try:
            await review_all(products, build_graph(McpTools(), AzureModel(client, args.model, budget)), budget, on_done)
        except (BudgetExceeded, ToolError, ServiceProblem) as error:
            sys.exit(f"停止，没有保存结果：{error}")

    summary = summarize(scores)
    show(summary, scores, details=not args.validation)
    print(f"\n模型 {args.model}：输入 {budget.input_tokens}，输出 {budget.output_tokens} token")
    path.write_text(json.dumps({
        "model": args.model, "group": name, "input_tokens": budget.input_tokens, "output_tokens": budget.output_tokens, "summary": summary, "runs": runs,
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"结果存在 {path.relative_to(ROOT)}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="evals.run")
    parser.add_argument("--model", default="gpt-large", help="Azure 里的部署名")
    parser.add_argument("--only", default="", help="只跑这几个调整组产品，用逗号分开")
    parser.add_argument("--label", default="", help="给结果文件加个名字，免得盖掉上一次的")
    parser.add_argument("--validation", action="store_true")
    options = parser.parse_args()
    if options.validation and options.only:
        parser.error("--validation 不能和 --only 一起用")
    asyncio.run(main(options))
