"""发给模型的内容和找到的问题不能变，否则第 5、6 阶段验证组的成绩不能再用。

fixtures/baseline.json 是改成英语之前录的（设计稿第 9 节第 5 条）。给人看的说明文字不比较，其他都要相同。
只有打算改流程、并且准备重新跑验证组时，才设 UPDATE_BASELINE=1 重新录。
"""

import hashlib
import json
import os
import re

import pytest
from langgraph.checkpoint.memory import InMemorySaver
from langgraph.types import Command

from food_label_agent.answers import (Allergens, Claims, Difference, Differences, Draft, Ingredient, Mention, Mentions, RuleSuggestion,
                                      Statement, Statements, StyledText)
from food_label_agent.change import build_change_graph
from food_label_agent.graph import build_graph
from food_label_agent.model import COMMON
from tests.fakes import FIXTURES, PASSAGE, FakeModel, FakeTools, claim, step

PATH = FIXTURES / "baseline.json"
CASES = sorted(p.stem for p in FIXTURES.glob("*-*.json")) + sorted(f"changes/{p.stem}" for p in (FIXTURES / "changes").glob("*.json"))
CLAIMS = {
    r"low in sodium|faible teneur en sodium": "LowInSodium", r"no added sugar|sans sucre ajouté": "NoAddedSugars",
    r"source of fibre|source de fibres|whole grain|grains entiers": "Other", r"reduced in sodium|réduit en sodium": "ReducedInSodium",
}
NOTE = "Not good. French copy says potage, not soupe"
RULE = {"id": "r0", "status": "Approved", "language": "Both", "text": "no contractions"}


def messy_model():
    """真的和编造的都回答一些，这样每条分支都会走到。"""

    def claims(data):
        found = [claim(t["entry"], t["field"], t["locale"], m.group(), subject)
                 for t in data["texts"] for pattern, subject in CLAIMS.items() for m in re.finditer(pattern, t["text"], re.IGNORECASE)]
        t = data["texts"][0]
        found += [claim(t["entry"], t["field"], t["locale"], "an invented claim"), claim(t["entry"], t["field"], t["locale"], t["text"][:4], "Other")]
        return Claims(claims=found)

    def allergens(data):
        names = [n.strip(" ()") for text in data["ingredients"].values() for n in re.split(r"[,(]", text)]
        return Allergens(ingredients=[Ingredient(ingredient=names[0], sources=["Milk"], certain=True),
                                      Ingredient(ingredient=names[-1], sources=["Sesame", "Fish"], certain=False),
                                      Ingredient(ingredient="an invented ingredient", sources=["Eggs"], certain=True)])

    def differences(data):
        pairs = {}
        for t in data["texts"]:
            pairs.setdefault((t["entry"], t["field"]), {})[t["locale"]] = t["text"]
        return Differences(differences=[Difference(entry=e, field=f, english=p.get("en-CA", "x")[:12], french=p.get("fr-CA", "x")[:12], explanation="x")
                                        for (e, f), p in pairs.items()])

    def mentions(data):
        found = [Mention(entry=c["entry"], locale=t["locale"], words=t["text"][:8]) for c in data["candidates"][::2] for t in c["texts"][:1]]
        return Mentions(mentions=found + [Mention(entry="soup-99-page", locale="en-CA", words="soup")])

    def statements(data):
        def one(t, phrase, before=True, replacement=""):
            return Statement(entry=t["entry"], field=t["field"], locale=t["locale"], phrase=phrase, topic="Ingredients",
                             about_this_product=True, true_before=before, true_after=False, replacement=replacement)
        a, b = data["texts"][0], data["texts"][-1]
        return Statements(statements=[one(a, a["text"][:6], replacement="new words"), one(b, b["text"][:6], before=False, replacement="12 g"),
                                      one(b, "invented words")])

    def draft(data):
        text = data["text"]
        for phrase in data["remove"]:
            text = text.replace(phrase, "")
        return Draft(text=text if data["previous_problem"] or data["feedback"] else data["text"])  # 第一次故意不合格

    return FakeModel(Claims=claims, Allergens=allergens, Differences=differences, Mentions=mentions, Statements=statements, Draft=draft,
                     StyledText=lambda data: StyledText(text=data["text"]),
                     RuleSuggestion=RuleSuggestion(is_lasting_rule=True, quote="French copy says potage, not soupe", language="French", text="potage, not soupe"),
                     EvidenceStep=lambda data: step("quote", quote=PASSAGE["quote"][:60]) if data["passages"] else step("search", "x"))


async def record(case):
    """跑到等人批准，全部拒绝并写原因，再全部批准，直到结束。"""
    tools, model, sent = FakeTools(case), messy_model(), []
    tools.rules.append(dict(RULE))
    ask = model.ask

    async def spy(instructions, data, answer_type):
        text = json.dumps([f"{COMMON}\n\n{instructions}", data, answer_type.model_json_schema()], ensure_ascii=False)
        sent.append(f"{answer_type.__name__} {hashlib.sha256(text.encode()).hexdigest()}")
        return await ask(instructions, data, answer_type)

    model.ask = spy
    flow_b = case.startswith("changes/")
    graph = (build_change_graph if flow_b else build_graph)(tools, model, InMemorySaver())
    config = {"configurable": {"thread_id": "t"}, "recursion_limit": 100}
    state = await graph.ainvoke(({"change": tools.data["change"]} if flow_b else {"product_id": case}) | {"submit": True, "issues": []}, config)
    for status, note in (("Rejected", NOTE), ("Approved", None), ("Approved", None)):
        if "__interrupt__" in state:
            tools.decide(status, note)
            state = await graph.ainvoke(Command(resume=True), config)

    report = state["report"]
    hide = ("explanation", "reasons", "reason", "citations")
    return json.loads(json.dumps({
        "sent": sorted(sent),  # 三条分支同时跑，先后不重要
        "issues": [{k: v for k, v in i.items() if k not in hide} | {"cited": [[c["reference"], c["quote"]] for c in i["citations"]]} for i in report["issues"]],
        "fixes": [{k: v for k, v in f.items() if k not in hide} | {"reasons": len(f["reasons"])} for f in report["fixes"]],
        "proposed": [{k: v for k, v in p["arguments"].items() if k not in hide} for p in tools.proposals.values()],
        "not_checked": len(report["not_checked"]),
    }))


@pytest.mark.parametrize("case", CASES)
async def test_nothing_but_wording_has_changed(case):
    actual = await record(case)
    if os.environ.get("UPDATE_BASELINE") == "1":
        saved = json.loads(PATH.read_text(encoding="utf-8")) if PATH.exists() else {}
        PATH.write_text(json.dumps(saved | {case: actual}, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    assert actual == json.loads(PATH.read_text(encoding="utf-8"))[case]
