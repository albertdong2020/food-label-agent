"""检索实验：查一次，和换说法最多查 3 次，哪个找到更多官方依据。先启动 MCP server，再运行：
    python -m evals.evidence --model gpt-large

每道题只跑一遍，同时得到两个数：第一次查询有没有找到，和全部查完有没有找到。这样比较的是同一批回答。
规则见 docs/decisions.md 第 32 条。
"""

import argparse
import asyncio
import json
import os
import re
import sys

from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider

from food_label_agent.graph import evidence_step
from food_label_agent.model import AzureModel, Budget, BudgetExceeded, create_client
from food_label_agent.tools import McpTools, ToolError

from .scoring import ROOT

FOLDER = ROOT / "eval" / "agent"
MAX_SEARCHES = 3  # 实验时的上限。agent 自己现在只查一次
KEEP_IF_MORE_BY = 2  # 多找到几题，才值得多查


def matches(reference, answers):
    """item 2 不能和 item 25 或 item 2.1 混在一起，所以后面不能再接数字或小数点。"""
    return any(re.fullmatch(re.escape(a) + r"(?![\d.]).*", reference) for a in answers)


async def ask_one(tools, model, question):
    item = {"subject": question["subject"], "phrase": question["claim"], "queries": [], "passages": []}
    seen, citations = [], None  # seen：每次查询后，一共看到了哪些条款
    while citations is None:
        before = len(item["queries"])
        item, citations = await evidence_step(tools, model, item, MAX_SEARCHES)
        if len(item["queries"]) > before:
            seen.append([p["reference"] for p in item["passages"]])
    found = [any(matches(r, question["answers"]) for r in references) for references in seen]
    return {
        "id": question["id"], "claim": question["claim"], "queries": item["queries"],
        "first": bool(found) and found[0], "final": bool(found) and found[-1],
        "quoted": citations[0]["reference"] if citations else "",
        "quoted_right": bool(citations) and matches(citations[0]["reference"], question["answers"]),
        "references": seen,
    }


def decide(results):
    """返回（查一次找到几题，最多 3 次找到几题，决定）。"""
    first, final = sum(r["first"] for r in results), sum(r["final"] for r in results)
    return first, final, "保留多次" if final - first >= KEEP_IF_MORE_BY else "只查一次"


async def main(args):
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    path = FOLDER / f"evidence-{args.model}.json"
    if path.exists():
        sys.exit(f"已经跑过了：{path.name}。每组只跑一次")
    questions = json.loads((FOLDER / "evidence-questions.json").read_text(encoding="utf-8"))
    budget, results = Budget(), []

    async with DefaultAzureCredential() as credential:
        model = AzureModel(create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default")), args.model, budget)
        for question in questions:
            budget.start_product()
            try:
                result = await ask_one(McpTools(), model, question)
            except (BudgetExceeded, ToolError) as error:
                sys.exit(f"停止，没有保存结果：{error}")
            results.append(result)
            sign = lambda ok: "有" if ok else "没有"
            print(f"{result['id']} {result['claim']}\n   第一次：{sign(result['first'])}，查完：{sign(result['final'])}（查了 {len(result['queries'])} 次），"
                  f"引用：{result['quoted'] or '无'} {'对' if result['quoted_right'] else '不对'}\n   {' | '.join(result['queries'])}", flush=True)

    first, final, decision = decide(results)
    print(f"\n找到正确条款：查一次 {first}/{len(results)}，最多 3 次 {final}/{len(results)}")
    print(f"引用的条款正确：{sum(r['quoted_right'] for r in results)}/{len(results)}")
    print(f"规则：多找到 {KEEP_IF_MORE_BY} 题或以上才保留多次。结论：{decision}")
    print(f"\n模型 {args.model}：输入 {budget.input_tokens}，输出 {budget.output_tokens} token")
    path.write_text(json.dumps({
        "model": args.model, "first": first, "final": final, "decision": decision,
        "input_tokens": budget.input_tokens, "output_tokens": budget.output_tokens, "results": results,
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"结果存在 {path.relative_to(ROOT)}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="evals.evidence")
    parser.add_argument("--model", required=True, help="Azure 里的部署名")
    asyncio.run(main(parser.parse_args()))
