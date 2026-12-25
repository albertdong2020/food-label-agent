"""记忆的 eval：8 段文字，比较有公司规定和没有公司规定。不需要 server，只能跑一次。
    python -m evals.memory
"""

import argparse
import asyncio
import json
import os
import sys

from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider

from food_label_agent import checks, prompts
from food_label_agent.answers import Draft
from food_label_agent.approval import MAX_DRAFTS, apply_rules, rules_for
from food_label_agent.model import AzureModel, Budget, create_client

from .change_scoring import read, score_memory, summarize_memory
from .run import ServiceProblem, raise_service_problem
from .scoring import ROOT

RESULTS = ROOT / "eval" / "memory"
QUESTIONS = ROOT / "data" / "memory" / "questions.json"
LANGUAGES = {"en-CA": "English", "fr-CA": "French"}


async def first_draft(model, question):
    """删掉宣传语，和流程里的第一步相同。两次都不合格就用原文，这一题自然不会合格。"""
    fix = {"field": "body", "locale": question["locale"], "old": question["text"], "phrases": question["phrases"], "sources": []}
    problem = ""
    for _ in range(MAX_DRAFTS):
        draft = await model.ask(prompts.DRAFT, {
            "text": fix["old"], "language": fix["locale"], "remove": fix["phrases"], "must_name": [], "feedback": "", "previous_problem": problem}, Draft)
        problem = checks.draft_problem(fix, draft.text.strip())
        if not problem:
            return draft.text.strip()
    return question["text"]


async def answer(model, question, rules):
    draft = await first_draft(model, question)
    wanted = rules_for({"field": "body", "locale": question["locale"]}, rules)
    styled, style = await apply_rules(model, draft, question["locale"], question["phrases"], wanted)
    return score_memory(question, draft, styled, style)


async def main(args):
    endpoint = os.environ.get("AZURE_OPENAI_ENDPOINT")
    if not endpoint:
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT")
    if list(RESULTS.glob("*.json")):
        sys.exit("记忆的题目已经跑过一次，不能再跑")
    data, budget, scores = read(QUESTIONS), Budget(), []
    rules = [{"language": LANGUAGES[r["locale"]], "text": r["text"]} for r in data["rules"]]  # 和 server 返回的格式相同

    async with DefaultAzureCredential() as credential:
        client = create_client(endpoint, get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))
        model = AzureModel(client, args.model, budget)
        for question in data["questions"]:
            budget.start_product()
            try:
                scores.append(await answer(model, question, rules))
            except Exception as error:  # 任何错误都停下。没有保存结果，就不算跑过
                try:
                    raise_service_problem(error)
                except ServiceProblem as problem:
                    error = problem
                sys.exit(f"停止，没有保存结果：{type(error).__name__}: {error}")
            s = scores[-1]
            print(f"\n{s['id']}（{s['rule']}）{'通过' if not s['with'] else '不合格：' + '；'.join(s['with'])}")
            print(f"  没有规定：{s['draft']}\n  有规定：  {s['styled']}", flush=True)

    summary = summarize_memory(scores)
    print()
    for name, value, passed in summary["checks"]:
        print(f"{'通过  ' if passed else '未达标'}  {name}：{value}")
    print(f"没有规定时合格的：{summary['without_rules']}/{len(scores)}（越少，越说明规定真的有用）")
    print(f"\n模型 {args.model}：输入 {budget.input_tokens}，输出 {budget.output_tokens} token")
    RESULTS.mkdir(parents=True, exist_ok=True)
    path = RESULTS / f"memory-{args.model}.json"
    path.write_text(json.dumps({"model": args.model, "input_tokens": budget.input_tokens, "output_tokens": budget.output_tokens,
                                "summary": summary, "scores": scores}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"结果存在 {path.relative_to(ROOT)}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="evals.memory")
    parser.add_argument("--model", default="gpt-large", help="Azure 里的部署名")
    asyncio.run(main(parser.parse_args()))
