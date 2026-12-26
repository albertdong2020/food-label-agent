"""命令行。
    python -m food_label_agent review soup-01      审核一个产品
    python -m food_label_agent change 变更文件.json  配方变更：找出所有受影响的内容
    python -m food_label_agent resume <运行编号>    批准或拒绝以后，接着做
"""

import argparse
import asyncio
import os
import sys
from datetime import datetime
from pathlib import Path

from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from langgraph.checkpoint.sqlite.aio import AsyncSqliteSaver
from langgraph.types import Command

from .change import BadChangeFile, build_change_graph, load_change
from .graph import build_graph
from .model import AzureModel, Budget, BudgetExceeded, create_client
from .tools import McpTools, ToolError

DATA = Path(__file__).parent.parent / ".data"
NAMES = {"E1": "缺少标志", "E2": "宣传语不合条件", "E3": "和正面标志冲突", "E4": "过敏原没有写明", "E5": "英法不一致", "CLAIM": "宣传语",
         "E6": "过时的说法", "E7": "可能不再需要标志", "MENTION": "提到这个产品"}
CHANGE_RUN = "change-"  # 流程 B 的运行编号这样开头，resume 时才知道用哪个流程


async def show(report, tools):
    print(f"\n=== {report['product_id']} 的报告")
    if change := report.get("change"):
        print(f"配方变更：{change['reason']}")
        for c in report["changed"]:
            percent = f"（每日值 {c['percentBefore']:g}% → {c['percentAfter']:g}%）" if c.get("percentBefore") is not None else ""
            print(f"- {c['field']}：{c['before']} → {c['after']}{percent}")
        print(f"没有关联、但提到这个产品的条目：{'、'.join(report['mentioned']) or '无'}")
        # 流程 B 的问题多一项 cause，分成两部分显示。
        groups = [(f"{title}（{name}）", decision, cause) for cause, name in (("change", "变更造成的"), ("existing", "原来就有的"))
                  for title, decision in (("确定的错误", "error"), ("需要人判断", "needs_human"))]
    else:
        groups = [("确定的错误", "error", None), ("需要人判断", "needs_human", None)]

    # 官方编号和日期只在显示时查，不影响流程的结果。
    references = sorted({c["reference"] for i in report["issues"] for c in i["citations"]})
    versions = {v["reference"]: v["summary"] for v in await tools.call("get_source_versions", references=references)} if references else {}
    for title, decision, cause in groups:
        found = [i for i in report["issues"] if i["decision"] == decision and i.get("cause") == cause]
        print(f"\n{title}：{len(found)} 处")
        for i in found:
            print(f"- [{NAMES[i['type']]}] {i['entry']} / {i['field'] or '-'} / {i['locale'] or '-'}\n  {i['explanation']}")
            if i.get("suggestion"):
                print(f"  参考文字：{i['suggestion']}")
            for c in i["citations"][:2]:
                print(f"  依据 {c['reference']}：{c['quote'][:160]}\n    {versions[c['reference']]}")
    if report["fixes"]:
        print("\n修改：")
        for f in report["fixes"]:
            print(f"- {f['entry']} / {f['field']} / {f['locale']}：{f['status'] or f['problem'] or '草稿，没有提交'}")
            if f.get("style_problem"):
                print(f"  没能按公司规定调整：{f['style_problem']}")
        rules = {f["suggested_rule"]["id"]: f["suggested_rule"] for f in report["fixes"] if f.get("suggested_rule")}
        if rules:
            print("\n从拒绝原因里看出来的公司规定。运行 review.ps1 确认以后才会记住：")
            for rule in rules.values():
                print(f"- {rule['text']}（{rule['status']}）")
    print("\n没有检查：")
    for n in report["not_checked"]:
        print(f"- {n}")


async def run(args):
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    change = load_change(Path(args.id)) if args.command == "change" else None  # 格式不对就在这里停下，不花 token
    DATA.mkdir(exist_ok=True)
    budget, tools = Budget(), McpTools()

    # 一个 async with 可以同时打开几样东西，结束时按相反的顺序关闭。
    async with (
        DefaultAzureCredential() as credential,
        AsyncSqliteSaver.from_conn_string(str(DATA / "checkpoints.db")) as checkpointer,
    ):
        client = create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))
        name = args.id if args.command != "change" else CHANGE_RUN + change["id"]
        run_id = args.id if args.command == "resume" else f"{name}-{datetime.now():%Y%m%d-%H%M%S}"
        build = build_change_graph if run_id.startswith(CHANGE_RUN) else build_graph
        graph = build(tools, AzureModel(client, args.model, budget), checkpointer)

        config = {"configurable": {"thread_id": run_id}, "recursion_limit": 100}
        if args.command == "resume":
            saved = await graph.aget_state(config)
            if not saved.next:
                sys.exit(f"没有正在等待的运行：{run_id}")
            # 在等人就继续；如果上次是中途出错，传 None 会从出错的那一步重来。
            state = await graph.ainvoke(Command(resume=True) if saved.interrupts else None, config)
        else:
            start = {"change": change} if change else {"product_id": args.id}
            state = await graph.ainvoke(start | {"submit": not args.no_submit, "issues": []}, config)

    if state.get("__interrupt__"):
        print(f"\n停下来等你批准：{len(state['__interrupt__'][0].value)} 条建议。\n"
              f"1. powershell -ExecutionPolicy Bypass -File ..\\scripts\\review.ps1\n"
              f"2. .venv\\Scripts\\python -m food_label_agent resume {run_id}")
    else:
        await show(state["report"], tools)
    print(f"\n模型 {args.model}：{budget.calls} 次，输入 {budget.input_tokens}，输出 {budget.output_tokens} token")


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="food_label_agent")
    parser.add_argument("command", choices=["review", "change", "resume"])
    parser.add_argument("id", help="产品编号、变更文件的路径，或者运行编号")
    parser.add_argument("--model", default="gpt-large", help="Azure 里的部署名")
    parser.add_argument("--no-submit", action="store_true", help="只写草稿，不提建议")
    try:
        asyncio.run(run(parser.parse_args()))
    except (BudgetExceeded, ToolError, BadChangeFile) as error:
        sys.exit(f"停止：{error}")


if __name__ == "__main__":
    main()
