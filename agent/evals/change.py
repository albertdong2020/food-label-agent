"""流程 B 的 eval。先启动 server，让它读同一组的产品：
    $env:Content__Folder = 'data/changes/tuning/products'; dotnet run --project src/FoodLabel.McpServer

    python -m evals.change --only soup-11-sodium,entree-11-seitan,cereal-12-sodium    先试 3 个
    python -m evals.change                                                          调整组 8 个
    python -m evals.change --validation                                             验证组 12 个，只能跑一次，只显示汇总
"""

import argparse
import asyncio
import json
import os
import sys

from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider

from food_label_agent.change import build_change_graph
from food_label_agent.model import AzureModel, Budget, BudgetExceeded, create_client
from food_label_agent.tools import McpTools, ToolError

from .change_scoring import CHANGES, load_group, score_change, summarize_changes
from .run import ServiceProblem, review_all
from .scoring import ROOT, load_sources

RESULTS = ROOT / "eval" / "change"


def show(summary, scores, details):
    print()
    for name, value, passed in summary["checks"]:
        print(f"{'通过  ' if passed else '未达标'}  {name}：{value}")
    print("\n类型  正确/应有  误报")
    for kind, (right, expected, wrong) in summary["by_type"].items():
        print(f"{kind}    {right}/{expected}       {wrong}")
    print(f"\n草稿：合格 {summary['drafts'][0]}/{summary['drafts'][1]}；运行失败的变更 {summary['failed']}")
    if details:
        for s in scores:
            not_right = [p for p in s["affected"] if p not in s["right"] and p not in s["missed"]]
            for label, items in (("漏掉", s["missed"]), ("判断不对", not_right), ("误报", s["wrong"]), ("原因写反", s["wrong_cause"]),
                                 ("交给人", s["needs_human"]), ("多出草稿", s["extra_drafts"])):
                for item in items:
                    print(f"{label}  {s['change']}：{' / '.join(x or '-' for x in item)}")


async def check_server(tools, group):
    """server 读的必须正好是这一组的产品，否则成绩没有意义。"""
    expected = {p.stem for p in (CHANGES / group / "products").glob("*.json")}
    actual = {p["id"] for p in await tools.call("list_products")}
    if actual != expected:
        sys.exit(f"server 读的不是 {group} 组的产品。请重新启动，并设置 Content__Folder = data/changes/{group}/products")


async def main(args):
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    group = "validation" if args.validation else "tuning"
    cases, answers, linked = load_group(group)
    names = list(cases)
    if args.only:
        names = args.only.split(",")
        if set(names) - set(cases):
            sys.exit(f"不在调整组里：{', '.join(set(names) - set(cases))}")

    path = RESULTS / f"{'trial' if args.only else group}-{args.model}{args.label and '-' + args.label}.json"
    if args.validation and list(RESULTS.glob("validation-*.json")):
        sys.exit("验证组已经跑过一次，不能再跑")
    if path.exists() and not args.only:
        sys.exit(f"已经有 {path.name}。每次的结果都要留下，请用 --label 另起名字")
    tools, sources, budget = McpTools(), load_sources(), Budget()
    try:
        await check_server(tools, group)
    except ToolError as error:
        sys.exit(str(error))
    RESULTS.mkdir(parents=True, exist_ok=True)
    scores, runs = [], []

    def on_done(number, name, report, error, usage):
        score = score_change(answers[name], report, linked, sources)
        scores.append(score)
        # 验证组不留下每个变更的细节，免得照着它改提示词。
        runs.append({"usage": usage} if args.validation else {"score": score, "usage": usage, "error": error, "report": report})
        result = f"{name} 正确 {len(score['right'])}/{len(score['affected'])}，漏掉 {len(score['missed'])}，误报 {len(score['wrong'])}" if not args.validation else ""
        print(f"{number}/{len(names)} {result} {usage['calls']} 次调用，{usage['tokens']} token {error if not args.validation else ''}", flush=True)

    async with DefaultAzureCredential() as credential:
        client = create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))
        graph = build_change_graph(tools, AzureModel(client, args.model, budget))
        start = lambda name: {"change": cases[name], "submit": False, "issues": [], "company_rules": []}  # 不用公司规定
        try:
            await review_all(names, graph, budget, on_done, start)
        except (BudgetExceeded, ToolError, ServiceProblem) as error:
            sys.exit(f"停止，没有保存结果：{error}")

    summary = summarize_changes(scores)
    show(summary, scores, details=not args.validation)
    print(f"\n模型 {args.model}：输入 {budget.input_tokens}，输出 {budget.output_tokens} token")
    path.write_text(json.dumps({
        "model": args.model, "group": "trial" if args.only else group, "input_tokens": budget.input_tokens, "output_tokens": budget.output_tokens,
        "summary": summary, "runs": runs}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"结果存在 {path.relative_to(ROOT)}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="evals.change")
    parser.add_argument("--model", default="gpt-large", help="Azure 里的部署名")
    parser.add_argument("--only", default="", help="只跑这几个调整组的变更，用逗号分开")
    parser.add_argument("--label", default="", help="给结果文件加个名字")
    parser.add_argument("--validation", action="store_true")
    options = parser.parse_args()
    if options.validation and options.only:
        parser.error("--validation 不能和 --only 一起用")
    asyncio.run(main(options))
