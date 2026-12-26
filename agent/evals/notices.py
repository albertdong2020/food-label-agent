"""读变更通知的 eval。先启动 server，让它读本机的 40 个产品：
    $env:Content__Folder = 'data/products'; dotnet run --project src/FoodLabel.McpServer

    python -m evals.notices                调整组 6 封
    python -m evals.notices --validation   验证组 12 封，只能跑一次，只显示汇总
    加 --round 2 用第二轮的题，见 docs/decisions.md 第 61 条

评的是代码核对以后、表单上的结果。评分办法见 docs/decisions.md 第 56 条。
"""

import argparse
import asyncio
import json
import os
import sys

from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider

from food_label_agent.model import AzureModel, Budget, BudgetExceeded, create_client
from food_label_agent.notice import read_notice
from food_label_agent.tools import McpTools, ToolError

from .run import ServiceProblem, raise_service_problem
from .scoring import ROOT

NOTICES, RESULTS = ROOT / "data" / "notices", ROOT / "eval" / "notice"
FIELDS = {"SaturatedFat": "saturatedFatGrams", "TransFat": "transFatGrams", "Sugars": "sugarsGrams", "Sodium": "sodiumMilligrams", "Calcium": "calciumMilligrams"}
FLAGS = {"SaturatedFat": "saturatedFat", "TransFat": "transFat", "Sugars": "sugars", "Sodium": "sodium", "Calcium": "calcium"}


def load(group):
    return json.loads((NOTICES / f"{group}.json").read_text(encoding="utf-8"))


def score_notice(answer, form):
    """form 是 None 表示运行失败：写清楚的都算没读对，该标的算没标，但没有填错。"""
    clear, right, silent, unflagged = [], [], [], []
    form = form or {"isNotice": None, "product": None, "values": [], "add": [], "remove": [], "notHandled": []}
    failed = form["isNotice"] is None

    def compare(name, expected, filled, blank):
        """expected 和 filled 是 None 表示没有。blank：表单上留空并说明了原因。"""
        if expected is not None:
            clear.append(name)
            if filled == expected:
                right.append(name)
                return
        if filled is not None:
            silent.append(f"{name}: {filled}")  # 填错，或者不该填
        elif expected is not None and not blank and not failed:
            silent.append(f"{name}: missing")

    def flagged(name, blank):
        if name in answer["flagged"] and not blank:
            unflagged.append(name)
            if not failed:
                silent.append(f"{name}: not flagged")

    product = form["product"] or {"id": None, "problem": None}
    compare("product", answer["product"], product["id"], product["problem"])
    flagged("product", product["problem"])

    values = {v["nutrient"]: v for v in form["values"]}
    for nutrient, field in FIELDS.items():
        v = values.get(nutrient, {"value": None, "unrounded": None, "problem": None})
        expected, filled = answer["changes"].get(field), v["value"]
        if nutrient == "Sodium":  # 取整前后算一项，两个都要对
            expected = expected if expected is None else (expected, answer["changes"]["unroundedSodiumMilligrams"])
            filled = filled if filled is None else (filled, v["unrounded"])
        compare(FLAGS[nutrient], expected, filled, v["problem"])
        flagged(FLAGS[nutrient], v["problem"])

    for kind in ("add", "remove"):
        filled, blank = [i["id"] for i in form[kind] if i["id"]], any(i["problem"] for i in form[kind])
        for item in answer[kind]:
            compare(f"{kind} {item}", item, item if item in filled else None, blank)
        silent += [f"{kind} {item}: not expected" for item in filled if item not in answer[kind]]
        flagged(kind, blank)

    unflagged += [f"notHandled {words}" for words in answer["notHandled"] if not any(words in text for text in form["notHandled"])]
    return {"clear": clear, "right": right, "silent": silent, "to_flag": len(answer["flagged"]) + len(answer["notHandled"]), "unflagged": unflagged,
            "kind_right": form["isNotice"] == answer["isNotice"], "failed": failed}


def summarize_notices(scores):
    silent, right, clear = sum(len(s["silent"]) for s in scores), sum(len(s["right"]) for s in scores), sum(len(s["clear"]) for s in scores)
    unflagged, to_flag, kinds = sum(len(s["unflagged"]) for s in scores), sum(s["to_flag"] for s in scores), sum(s["kind_right"] for s in scores)
    return {"checks": [
        ["20 读错或漏掉，表单上却没有标出来", f"{silent} 处", silent == 0],
        ["21 写清楚的项目读对", f"{right}/{clear}（{right / clear:.1%}）", right / clear >= 0.95],
        ["22 没写清楚、矛盾、不支持的，标出来请人处理", f"{to_flag - unflagged}/{to_flag}", unflagged == 0],
        ["23 是不是变更通知分对", f"{kinds}/{len(scores)}", kinds == len(scores)],
    ], "failed": sum(s["failed"] for s in scores)}


async def main(args):
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    group = ("" if args.round == 1 else f"round{args.round}-") + ("validation" if args.validation else "tuning")
    if not (NOTICES / f"{group}.json").exists():
        sys.exit(f"还没有 {group}.json")
    path = RESULTS / f"{group}-{args.model}{args.label and '-' + args.label}.json"
    if args.validation and list(RESULTS.glob(f"{group}-*.json")):
        sys.exit("验证组已经跑过一次，不能再跑")
    if path.exists():
        sys.exit(f"已经有 {path.name}。每次的结果都要留下，请用 --label 另起名字")
    notices, tools, budget, scores, runs = load(group), McpTools(), Budget(), [], []

    try:
        actual = {p["id"] for p in await tools.call("list_products")}
    except ToolError as error:
        sys.exit(str(error))
    if actual != {p.stem for p in (ROOT / "data" / "products").glob("*.json")}:
        sys.exit("server 读的不是原来的 40 个产品。请重新启动，并设置 Content__Folder = data/products")

    async with DefaultAzureCredential() as credential:
        client = create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))
        model = AzureModel(client, args.model, budget)
        for number, notice in enumerate(notices, 1):
            budget.start_product()
            before, form, error = budget.tokens, None, ""
            try:
                form = await read_notice(tools, model, notice["text"])
            except (BudgetExceeded, ToolError) as problem:
                sys.exit(f"停止，没有保存结果：{problem}")
            except Exception as e:  # 模型的错误种类很多，这里要的是记下来，不是处理
                try:
                    raise_service_problem(e)
                except ServiceProblem as problem:
                    sys.exit(f"停止，没有保存结果：{problem}")
                error = f"{type(e).__name__}: {e}"[:300]
            score, tokens = score_notice(notice["answer"], form), budget.tokens - before
            scores.append(score)
            # 验证组不留下每一封的细节，免得照着它改提示词。
            runs.append({"tokens": tokens} if args.validation else {"id": notice["id"], "tokens": tokens, "score": score, "error": error, "form": form})
            print(f"{number}/{len(notices)} {tokens} token" + ("" if args.validation else
                  f"  {notice['id']} 读对 {len(score['right'])}/{len(score['clear'])}  没标出：{score['silent'] or '无'}  该标没标：{score['unflagged'] or '无'} {error}"), flush=True)

    summary = summarize_notices(scores)
    print()
    for name, value, passed in summary["checks"]:
        print(f"{'通过  ' if passed else '未达标'}  {name}：{value}")
    print(f"\n运行失败 {summary['failed']}。模型 {args.model}：输入 {budget.input_tokens}，输出 {budget.output_tokens} token，一封最多 {max(r['tokens'] for r in runs)}")
    RESULTS.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps({"model": args.model, "group": group, "input_tokens": budget.input_tokens, "output_tokens": budget.output_tokens,
                                "summary": summary, "runs": runs}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"结果存在 {path.relative_to(ROOT)}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="evals.notices")
    parser.add_argument("--model", default="gpt-large", help="Azure 里的部署名")
    parser.add_argument("--label", default="", help="给结果文件加个名字")
    parser.add_argument("--round", type=int, choices=(1, 2), default=1, help="第几轮的题")
    parser.add_argument("--validation", action="store_true")
    asyncio.run(main(parser.parse_args()))
