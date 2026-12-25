"""命令行。
    python -m food_label_agent review soup-01      审核一个产品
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

from .graph import build_graph
from .model import AzureModel, Budget, BudgetExceeded, create_client
from .tools import McpTools, ToolError

DATA = Path(__file__).parent.parent / ".data"
NAMES = {"E1": "缺少标志", "E2": "宣传语不合条件", "E3": "和正面标志冲突", "E4": "过敏原没有写明", "E5": "英法不一致", "CLAIM": "宣传语"}


def show(report):
    print(f"\n=== {report['product_id']} 的报告")
    for title, decision in (("确定的错误", "error"), ("需要人判断", "needs_human")):
        found = [i for i in report["issues"] if i["decision"] == decision]
        print(f"\n{title}：{len(found)} 处")
        for i in found:
            print(f"- [{NAMES[i['type']]}] {i['entry']} / {i['field']} / {i['locale'] or '-'}\n  {i['explanation']}")
            for c in i["citations"][:2]:
                print(f"  依据 {c['reference']}：{c['quote'][:160]}")
    if report["fixes"]:
        print("\n修改：")
        for f in report["fixes"]:
            print(f"- {f['entry']} / {f['field']} / {f['locale']}：{f['status'] or f['problem'] or '草稿，没有提交'}")
    print("\n没有检查：")
    for n in report["not_checked"]:
        print(f"- {n}")


async def run(args):
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    DATA.mkdir(exist_ok=True)
    budget = Budget()

    # 一个 async with 可以同时打开几样东西，结束时按相反的顺序关闭。
    async with (
        DefaultAzureCredential() as credential,
        AsyncSqliteSaver.from_conn_string(str(DATA / "checkpoints.db")) as checkpointer,
    ):
        client = create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))
        graph = build_graph(McpTools(), AzureModel(client, args.model, budget), checkpointer)

        run_id = args.id if args.command == "resume" else f"{args.id}-{datetime.now():%Y%m%d-%H%M%S}"
        config = {"configurable": {"thread_id": run_id}, "recursion_limit": 100}
        if args.command == "resume":
            saved = await graph.aget_state(config)
            if not saved.next:
                sys.exit(f"没有正在等待的运行：{run_id}")
            # 在等人就继续；如果上次是中途出错，传 None 会从出错的那一步重来。
            state = await graph.ainvoke(Command(resume=True) if saved.interrupts else None, config)
        else:
            state = await graph.ainvoke({"product_id": args.id, "submit": not args.no_submit, "issues": []}, config)

    if state.get("__interrupt__"):
        print(f"\n停下来等你批准：{len(state['__interrupt__'][0].value)} 条建议。\n"
              f"1. powershell -ExecutionPolicy Bypass -File ..\\scripts\\review.ps1\n"
              f"2. python -m food_label_agent resume {run_id}")
    else:
        show(state["report"])
    print(f"\n模型 {args.model}：{budget.calls} 次，输入 {budget.input_tokens}，输出 {budget.output_tokens} token")


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="food_label_agent")
    parser.add_argument("command", choices=["review", "resume"])
    parser.add_argument("id", help="产品编号，或者运行编号")
    parser.add_argument("--model", default="gpt-large", help="Azure 里的部署名")
    parser.add_argument("--no-submit", action="store_true", help="只写草稿，不提建议")
    try:
        asyncio.run(run(parser.parse_args()))
    except (BudgetExceeded, ToolError) as error:
        sys.exit(f"停止：{error}")


if __name__ == "__main__":
    main()
