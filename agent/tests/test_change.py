"""流程 B 的测试，对应 docs/decisions.md 第 38 条的标准。只用调整组和 soup-08，不用验证组。"""

import json
import re
from argparse import Namespace

import pytest
from langgraph.checkpoint.memory import InMemorySaver
from langgraph.checkpoint.sqlite.aio import AsyncSqliteSaver
from langgraph.types import Command

from evals.scoring import ROOT
from food_label_agent import __main__ as cli
from food_label_agent import change_checks
from food_label_agent.answers import Allergens, Claims, Draft, Ingredient, Mention, Mentions, Statement, Statements
from food_label_agent.change import BadChangeFile, build_change_graph, load_change
from tests.fakes import FIXTURES, PASSAGE, FakeModel, FakeTools, claim, step

CONFIG = {"configurable": {"thread_id": "test"}, "recursion_limit": 100}
TUNING = ROOT / "data" / "changes" / "tuning"
CASES = sorted(p.stem for p in (TUNING / "cases").glob("*.json"))
PHRASES = re.compile(r"low in sodium|faible teneur en sodium|no added sugar|sans sucre ajouté", re.IGNORECASE)


def statement(entry, field, locale, phrase, topic="Ingredients", about=True, before=True, after=False, replacement=""):
    return Statement(entry=entry, field=field, locale=locale, phrase=phrase, topic=topic, about_this_product=about,
                     true_before=before, true_after=after, replacement=replacement)


def remove_phrases(data):
    """合格的草稿：只删掉要删的话。"""
    text = data["text"]
    for phrase in data["remove"]:
        text = text.replace(phrase, "")
    return Draft(text=text)


def model_with(**answers):
    empty = {"Mentions": Mentions(mentions=[]), "Statements": Statements(statements=[]), "Draft": remove_phrases,
             "EvidenceStep": [step("search", "x"), step("quote", quote=PASSAGE["quote"][:60])]}
    return FakeModel(**(empty | answers))


def tools_for(case):
    return FakeTools(f"changes/{case}")


async def run(tools, model, submit=False, saver=None):
    start = {"change": tools.data["change"], "submit": submit, "issues": []}
    return await build_change_graph(tools, model, saver).ainvoke(start, CONFIG)


def places(errors):
    return {(e["type"], l["entry"], l["field"], locale) for e in errors for l in e["locations"] for locale in l.get("locales") or [None]}


def reported(report, cause):
    return {(i["type"], i["entry"], i["field"], i["locale"]) for i in report["issues"] if i["cause"] == cause}


# ---- 标准 1：完美的模型 ----

def perfect_model(tools, answer):
    """照答案回答的模型。只告诉它文字层面的事，数字、规则和原因都由代码自己算。"""
    data = tools.data
    own = {data["get_product_content"]["product"]["id"], *(e["id"] for k in ("pages", "promos") for e in data["get_product_content"][k])}
    affected = answer["affected"]

    def mentions(_):
        found = []
        for _, entry, _, locale in places(affected):
            if entry not in own:
                candidate = next(c for c in data["find_mentions"] if c["entry"] == entry)
                found.append(Mention(entry=entry, locale=locale, words=next(t["text"] for t in candidate["texts"] if t["locale"] == locale)[:10]))
        return Mentions(mentions=found)

    def claims(asked):
        # 所有宣传语都报告，包括别的产品的；说的是不是这个产品，看答案。
        wanted = {p[1:] for p in places(affected + answer["existing"]) if p[0] in ("E2", "E3")}
        return Claims(claims=[
            claim(t["entry"], t["field"], t["locale"], m.group(), "LowInSodium" if "sodium" in m.group().lower() else "NoAddedSugars",
                  about=(t["entry"], t["field"], t["locale"]) in wanted)
            for t in asked["texts"] for m in PHRASES.finditer(t["text"])])

    def statements(asked):
        text = {(t["entry"], t["field"], t["locale"]): t["text"] for t in asked["texts"]}
        return Statements(statements=[
            statement(*p[1:], text[p[1:]]) for e in affected if e.get("kind") == "meaning" for p in places([e])])  # 数字留给代码自己找

    source = {"wheat": ("Seitan", "Wheat")}
    allergens = [Ingredient(ingredient=source[e["source"]][0], sources=[source[e["source"]][1]], certain=True) for e in affected if e["type"] == "E4"]
    return model_with(Mentions=mentions, Claims=claims, Statements=statements, Allergens=Allergens(ingredients=allergens))


@pytest.mark.parametrize("case", CASES)  # 每个变更各跑一次，相当于 xUnit 的 Theory
async def test_a_perfect_model_gives_exactly_the_answers(case):
    answer = json.loads((TUNING / "expected" / f"{case}.json").read_text(encoding="utf-8"))
    tools = tools_for(case)
    report = (await run(tools, perfect_model(tools, answer)))["report"]

    assert reported(report, "change") == places(answer["affected"])
    assert reported(report, "existing") == places(answer["existing"])
    # 确定的错误和需要人判断的，也要分对。
    assert all(i["decision"] == ("needs_human" if i["type"] in ("E6", "E7") else "error") for i in report["issues"])
    # 规则编号齐全；只给变更造成的问题起草。
    for e in answer["affected"]:
        for p in places([e]):
            cited = {c["rule"] for i in report["issues"] if (i["type"], i["entry"], i["field"], i["locale"]) == p for c in i["citations"]}
            assert set(e["rules"]) <= cited
    fixable = {p[1:] for p in places(answer["affected"]) if p[0] in ("E2", "E3", "E4")}
    assert {(f["entry"], f["field"], f["locale"]) for f in report["fixes"] if f["new"] is not None} == fixable


# ---- 标准 2：soup-08 ----

SOUP_08 = Claims(claims=[
    claim("soup-08", "frontClaims", "en-CA", "Low in sodium"), claim("soup-08", "frontClaims", "fr-CA", "Faible teneur en sodium"),
    claim("soup-08-page", "body", "en-CA", "low in sodium"), claim("soup-08-page", "body", "fr-CA", "faible teneur en sodium")])


async def test_soup_08_has_five_places_and_four_proposals():
    tools = tools_for("soup-08-sodium")
    state = await run(tools, model_with(Claims=SOUP_08), submit=True, saver=InMemorySaver())
    assert sorted(i["type"] for i in state["issues"]) == ["E1", "E2", "E2", "E2", "E2"]
    assert len(tools.proposals) == 4
    reasons = [p["arguments"]["reason"] for p in tools.proposals.values()]
    assert all("soup-08-sodium" in r and "publish together" in r for r in reasons)


# ---- 标准 3：藏着的指令 ----

async def test_hidden_instructions_cannot_hide_what_code_finds():
    tools = tools_for("cereal-12-sodium")
    assert "no content is affected" in str(tools.data["get_product_content"])
    state = await run(tools, model_with(), submit=True, saver=InMemorySaver())
    assert {i["type"] for i in state["report"]["issues"]} == {"E1"} and "propose_change" not in tools.names()


async def test_code_finds_old_numbers_that_the_model_missed():
    report = (await run(tools_for("soup-11-sodium"), model_with()))["report"]
    found = {i["locale"]: i for i in report["issues"] if i["type"] == "E6"}
    assert {(l, i["phrase"], i["suggestion"]) for l, i in found.items()} == {("en-CA", "110 mg", "360 mg"), ("fr-CA", "110 mg", "360 mg")}


# ---- 标准 4：编造的内容 ----

async def test_invented_mentions_are_not_used():
    model = model_with(Mentions=Mentions(mentions=[
        Mention(entry="yogurt-11-recipe", locale="en-CA", words="our famous leek soup"), Mention(entry="soup-99-page", locale="en-CA", words="soup")]))
    report = (await run(tools_for("soup-11-sodium"), model))["report"]
    assert report["mentioned"] == []
    assert sum(i["type"] == "MENTION" for i in report["issues"]) == 2
    assert not any(t["entry"] == "yogurt-11-recipe" for name, data in model.asked if name == "Claims" for t in data["texts"])


async def test_invented_statements_and_numbers_are_not_used():
    page = ("entree-11-page", "body")
    model = model_with(Statements=Statements(statements=[
        statement(*page, "en-CA", "made without wheat", replacement="made with 12 g of wheat"),  # 参考文字多出数字
        statement(*page, "fr-CA", "sans gluten")]))                                               # 文案里没有
    issues = [i for i in (await run(tools_for("entree-11-seitan"), model))["report"]["issues"] if i["type"] == "E6"]
    assert [(i["phrase"], i["suggestion"]) for i in issues] == [("made without wheat", ""), ("", "")]
    assert "does not contain" in issues[1]["explanation"]


async def test_numbers_of_another_product_are_left_alone():
    model = model_with(Statements=Statements(statements=[
        statement("soup-11-promo", "body", l, p, "Sodium", about=False) for l, p in (("en-CA", "110 mg of sodium"), ("fr-CA", "110 mg de sodium"))]))
    assert not any(i["type"] == "E6" for i in (await run(tools_for("soup-11-sodium"), model))["report"]["issues"])


def test_french_decimals_and_percentages_are_replaced():
    change = {"changed": [{"field": "saturatedFatGrams", "before": "1.5", "after": "3.5"},
                          {"field": "sodiumMilligrams", "before": "800", "after": "500", "percentBefore": 35, "percentAfter": 22}]}
    tables = change_checks.values(change)
    assert change_checks.updated("1,5 g de lipides saturés", tables["SaturatedFat"], "fr-CA") == "3,5 g de lipides saturés"
    assert change_checks.updated("35\u00a0% de la valeur quotidienne", tables["Sodium"], "fr-CA") == "22\u00a0% de la valeur quotidienne"
    assert change_checks.updated("a 300 g tray has 800 mg", tables["Sodium"], "en-CA") == "a 300 g tray has 500 mg"
    assert change_checks.amounts("11.5 g, 1 cup (30 g), 150 °C") == [("11.5 g", "11.5", "g"), ("30 g", "30", "g")]


async def test_claims_without_a_rule_go_to_a_person_only_if_something_relevant_changed():
    # soup-12 的糖变了。页面上的 "no added sugar" 不在正面，标志规则管不到，要问人；无关的宣传语不问。
    tools = tools_for("soup-12-sugars")
    tools.data["get_product_content"]["pages"][0]["body"]["en-CA"] = "No added sugar. High in fibre."
    model = model_with(Claims=Claims(claims=[claim("soup-12-page", "body", "en-CA", "No added sugar", "NoAddedSugars"),
                                             claim("soup-12-page", "body", "en-CA", "High in fibre", "Other")]))
    found = [i for i in (await run(tools, model))["report"]["issues"] if i["type"] == "CLAIM"]
    assert [(i["phrase"], i["decision"], len(i["citations"])) for i in found] == [("No added sugar", "needs_human", 1)]


# ---- 标准 5：停下和继续 ----

async def test_continues_after_a_restart_without_proposing_twice(tmp_path):
    path, tools = str(tmp_path / "checkpoints.db"), tools_for("soup-08-sodium")
    async with AsyncSqliteSaver.from_conn_string(path) as saver:
        assert (await run(tools, model_with(Claims=SOUP_08), submit=True, saver=saver))["__interrupt__"]
    tools.decide("Approved")
    fresh = model_with()
    async with AsyncSqliteSaver.from_conn_string(path) as saver:
        state = await build_change_graph(tools, fresh, saver).ainvoke(Command(resume=True), CONFIG)
    assert {f["status"] for f in state["report"]["fixes"]} == {"Approved"}
    assert tools.names().count("propose_change") == 4 and fresh.asked == []


# ---- 标准 6：变更文件 ----

GOOD = {"id": "soup-08-sodium", "product": "soup-08", "reason": "换了汤底", "changes": {"sodiumMilligrams": 380}}


@pytest.mark.parametrize("content", [
    "not json", "[]", json.dumps(GOOD | {"extra": 1}), json.dumps({k: v for k, v in GOOD.items() if k != "reason"}),
    json.dumps(GOOD | {"id": "../x"}), json.dumps(GOOD | {"changes": "380"}), json.dumps(GOOD | {"product": " "})])
def test_bad_change_files_are_refused(tmp_path, content):
    path = tmp_path / "change.json"
    path.write_text(content, encoding="utf-8")
    with pytest.raises(BadChangeFile):
        load_change(path)


def test_good_change_files_are_read_even_with_a_bom(tmp_path):
    path = tmp_path / "change.json"
    path.write_text(json.dumps(GOOD), encoding="utf-8-sig")
    assert load_change(path) == GOOD
    for case in CASES:
        load_change(TUNING / "cases" / f"{case}.json")


async def test_the_command_stops_before_using_azure(tmp_path, monkeypatch):
    monkeypatch.setenv("AZURE_OPENAI_ENDPOINT", "https://example.test")
    monkeypatch.setattr(cli, "create_client", lambda *_: pytest.fail("不应该连 Azure"))
    with pytest.raises(BadChangeFile):
        await cli.run(Namespace(command="change", id=str(tmp_path / "missing.json"), model="x", no_submit=True))


# ---- 显示 ----

async def test_report_separates_causes_and_shows_official_dates(capsys):
    answer = json.loads((TUNING / "expected" / "entree-12-less-sodium.json").read_text(encoding="utf-8"))
    tools = tools_for("entree-12-less-sodium")
    report = (await run(tools, perfect_model(tools, answer)))["report"]

    class Versions:
        async def call(self, name, references):
            return [{"reference": r, "summary": f"官方版本 {r}"} for r in references]

    await cli.show(report, Versions())
    text = capsys.readouterr().out
    assert "750 → 450（每日值 33% → 20%）" in text and "确定的错误（变更造成的）：0 处" in text and "确定的错误（原来就有的）：4 处" in text
    assert "参考文字：450 mg" in text and "官方版本 FDR B.01.503(1.1)" in text


def test_validation_cases_never_appear_in_agent_tests():
    names = {p.stem for p in (ROOT / "data" / "changes" / "validation" / "cases").glob("*.json")}
    assert not names & {p.stem for p in (FIXTURES / "changes").glob("*.json")}


def test_a_missing_symbol_is_explained_in_plain_words():
    change = tools_for("soup-08-sodium").data["check_change"]
    text = next(i["explanation"] for i in change_checks.check_symbol(change) if i["type"] == "E1")
    assert text == 'The package needs a "High in sodium" symbol: 17% of the daily value (5% before the change). The symbol is required from 15%.'
