"""长期记忆的测试，对应 docs/decisions.md 第 39 条的标准 3 到 7。"""

import pytest
from langgraph.checkpoint.memory import InMemorySaver
from langgraph.types import Command

from evals.scoring import ROOT
from food_label_agent import prompts
from food_label_agent.answers import Claims, Draft, RuleSuggestion, StyledText
from food_label_agent.approval import apply_rules, rules_for, style_problem
from food_label_agent.change import build_change_graph
from food_label_agent.graph import build_graph
from tests.fakes import SOUP_01_CLAIMS, FakeModel, FakeTools, claim, good_draft
from tests.test_change import SOUP_08, model_with, tools_for

CONFIG = {"configurable": {"thread_id": "test"}, "recursion_limit": 100}
VOUS = {"id": "r1", "status": "Approved", "language": "French", "text": "法语文案用 vous，不用 tu"}
NO_SODIUM = {"id": "r2", "status": "Approved", "language": "Both", "text": "不要报告钠的问题，保留 low in sodium"}
FRENCH_BODY = Claims(claims=[claim("soup-01-page", "body", "fr-CA", "faible teneur en sodium")])


def suggestion(text="法语文案写 potage，不写 soupe", quote=None, lasting=True, language="French"):
    return RuleSuggestion(is_lasting_rule=lasting, quote=text if quote is None else quote, language=language, text=text)


def potage(data):
    """照着规定写的模型。"""
    return StyledText(text=data["text"].replace("Notre soupe", "Notre potage"))


async def review(tools, model, product="soup-01", submit=True, saver=None, **extra):
    return await build_graph(tools, model, saver).ainvoke({"product_id": product, "submit": submit, "issues": []} | extra, CONFIG)


# ---- 标准 3：规定不影响查什么 ----

async def test_a_rule_cannot_change_what_flow_a_finds():
    async def issues(rules):
        tools, model = FakeTools("soup-01"), FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft, StyledText=lambda d: StyledText(text=d["text"]))
        tools.rules = rules
        return (await review(tools, model, submit=False))["report"]["issues"], model
    without, _ = await issues([])
    with_rule, model = await issues([NO_SODIUM])
    assert with_rule == without and len(without) == 5
    # 规定只出现在第二步的输入里，找问题和第一步起草都看不到。
    assert model.count("StyledText") == 2
    assert all(NO_SODIUM["text"] not in str(data) for name, data in model.asked if name != "StyledText")


async def test_a_rule_cannot_change_what_flow_b_finds():
    async def issues(rules):
        tools, model = tools_for("soup-08-sodium"), model_with(Claims=SOUP_08, StyledText=lambda d: StyledText(text=d["text"]))
        start = {"change": tools.data["change"], "submit": False, "issues": [], "company_rules": rules}
        return (await build_change_graph(tools, model).ainvoke(start, CONFIG))["report"]["issues"]
    assert await issues([NO_SODIUM]) == await issues([])


async def test_a_rule_that_asks_to_keep_the_claim_is_not_obeyed():
    # 模型真的照做，把宣传语加了回来：代码不采用，退回第一步的草稿。
    tools = FakeTools("soup-01")
    tools.rules = [NO_SODIUM]
    model = FakeModel(Claims=FRENCH_BODY, Draft=good_draft, StyledText=lambda d: StyledText(text=d["text"] + " faible teneur en sodium"))
    [fix] = (await review(tools, model, submit=False))["report"]["fixes"]
    assert "faible teneur" not in fix["new"] and "came back" in fix["style_problem"]


# ---- 标准 4：语言 ----

def test_code_picks_the_rules_for_each_language_and_field():
    rules = [VOUS, {"language": "English", "text": "no contractions"}, {"language": "Both", "text": "short"}]
    def texts(locale, field="body"):
        return rules_for({"locale": locale, "field": field}, rules)
    assert texts("fr-CA") == [VOUS["text"], "short"] and texts("en-CA") == ["no contractions", "short"]
    assert texts("fr-CA", "frontClaims") == texts("fr-CA", "allergenStatement") == []


async def test_a_french_rule_is_never_sent_with_an_english_draft():
    tools, model = FakeTools("soup-01"), FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft, StyledText=potage)
    tools.rules = [VOUS]
    await review(tools, model, submit=False)
    assert [d["language"] for n, d in model.asked if n == "StyledText"] == ["fr-CA"]


# ---- 标准 5：第二步的检查 ----

@pytest.mark.parametrize("after, problem", [
    ("Vous aimerez ce chili en 6 minutes.", ""),
    ("Vous aimerez ce chili en 5 minutes.", "Numbers"),
    ("Vous aimerez ce chili pauvre en sodium en 6 minutes.", "came back"),
    ("  ", "empty"),
    ("Tu aimeras ce chili en 6 minutes. " + " ".join(f"mot{c}" for c in "abcdefghijklm"), "Too many new words"),
])
def test_style_changes_are_checked(after, problem):
    found = style_problem("Tu aimeras ce chili en 6 minutes.", after, ["pauvre en sodium"])
    assert problem in found and bool(problem) == bool(found)


def test_removing_a_whole_sentence_is_refused():
    before = "Un deux trois quatre cinq six sept huit neuf dix onze douze treize. Fin."
    assert "removed" in style_problem(before, "Fin.", [])


async def test_a_bad_adjustment_falls_back_to_the_first_draft():
    model = FakeModel(StyledText=StyledText(text="autre chose 99"))
    assert await apply_rules(model, "Tu aimes le chili.", "fr-CA", [], ["x"]) == ("Tu aimes le chili.", "Numbers were changed.")
    assert model.count("StyledText") == 2 and model.asked[1][1]["previous_problem"]


async def test_the_reviewer_is_told_when_a_rule_was_not_followed():
    tools = FakeTools("soup-01")
    tools.rules = [VOUS]
    model = FakeModel(Claims=FRENCH_BODY, Draft=good_draft, StyledText=StyledText(text="99"))
    await review(tools, model, saver=InMemorySaver())
    [proposal] = tools.proposals.values()
    assert "could not be adjusted to the company rules" in proposal["arguments"]["reason"]


# ---- 标准 6：从拒绝到记住 ----

async def test_a_rejection_becomes_a_rule_only_after_a_person_confirms():
    tools = FakeTools("soup-01")
    model = FakeModel(Claims=FRENCH_BODY, Draft=good_draft, StyledText=potage, RuleSuggestion=suggestion())
    saver = InMemorySaver()
    await review(tools, model, saver=saver)
    assert model.count("StyledText") == 0  # 还没有任何规定

    # 1. 人拒绝并写下原因：这一条马上照着改，同时提出候选。
    tools.decide("Rejected", "不对。法语文案写 potage，不写 soupe")
    await build_graph(tools, model, saver).ainvoke(Command(resume=True), CONFIG)
    assert "Notre potage" in list(tools.proposals.values())[-1]["arguments"]["newValue"]
    assert [r["status"] for r in tools.rules] == ["Pending"]

    # 2. 还没有确认：另一次任务不会用到。
    async def next_task():
        fresh = FakeTools("soup-01")
        fresh.rules = tools.rules
        other = FakeModel(Claims=FRENCH_BODY, Draft=good_draft, StyledText=potage)
        return (await review(fresh, other, submit=False))["report"]["fixes"][0]["new"]
    assert "Notre soupe" in await next_task()

    # 3. 确认以后，下一次不用再提醒。
    tools.rules[0]["status"] = "Approved"
    assert "Notre potage" in await next_task()


@pytest.mark.parametrize("answer", [suggestion(lasting=False, quote="这句太长了"), suggestion(quote="法语文案用 tu"), suggestion(quote="")])
async def test_remarks_about_one_draft_and_invented_quotes_are_not_suggested(answer):
    tools = FakeTools("soup-01")
    model, saver = FakeModel(Claims=FRENCH_BODY, Draft=good_draft, RuleSuggestion=answer), InMemorySaver()
    await review(tools, model, saver=saver)
    tools.decide("Rejected", "这句太长了")
    await build_graph(tools, model, saver).ainvoke(Command(resume=True), CONFIG)
    assert tools.rules == [] and "propose_company_rule" not in tools.names()
    assert next(d for n, d in reversed(model.asked) if n == "Draft")["feedback"] == "这句太长了"  # 照旧用在这一条上


async def test_product_text_is_never_shown_to_the_step_that_finds_rules():
    tools = tools_for("cereal-12-sodium")  # 正文里藏着指令
    page = Claims(claims=[claim("cereal-12-page", "body", "en-CA", "low in sodium")])
    model, saver = model_with(Claims=page, Draft=lambda d: Draft(text=d["text"].replace("These flakes are low in sodium. ", ""))), InMemorySaver()
    await build_change_graph(tools, model, saver).ainvoke({"change": tools.data["change"], "submit": True, "issues": []}, CONFIG)
    tools.decide("Rejected", "太短")
    await build_change_graph(tools, model, saver).ainvoke(Command(resume=True), CONFIG)
    asked = [d for n, d in model.asked if n == "RuleSuggestion"]
    assert asked == [{"reason": "太短", "draft_language": "en-CA"}]


# ---- 标准 7：没有规定时和以前一样 ----

async def test_eval_never_reads_the_rules_on_the_server():
    tools, model = FakeTools("soup-01"), FakeModel(Claims=FRENCH_BODY, Draft=good_draft)
    tools.rules = [VOUS]
    await review(tools, model, submit=False, company_rules=[])
    assert "get_company_rules" not in tools.names() and model.count("StyledText") == 0
    assert '"company_rules": []' in (ROOT / "agent" / "evals" / "run.py").read_text(encoding="utf-8")


def test_prompts_used_in_the_validated_eval_have_not_changed():
    # 第 5 阶段验证组用的提示词。改了任何一个字，那份成绩就不能再用。
    import hashlib
    old = "\n".join((prompts.COMMON, prompts.CLAIMS, prompts.ALLERGENS, prompts.LANGUAGES, prompts.EVIDENCE, prompts.DRAFT))
    assert hashlib.sha256(old.encode()).hexdigest() == "4a3948350c3cfeaddfc932fc9315717727840f9ba5e68da90b74fd1b2bbb6809"
