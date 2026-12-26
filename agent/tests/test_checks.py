"""代码检查的测试。pytest 会自动运行所有以 test_ 开头的函数，用 assert 判断对错。"""

import pytest

from food_label_agent import checks
from tests.fakes import FakeTools, claim


def data(product_id):
    d = FakeTools(product_id).data
    return d["get_product_content"], d["check_label_rules"], d["check_allergen_sources"]


def places(issues, kind, decision="error"):
    return {(i["entry"], i["field"], i["locale"]) for i in issues if i["type"] == kind and i["decision"] == decision}


def test_missing_symbol_is_reported_without_asking_the_model():
    _, rules, _ = data("soup-01")
    [found] = checks.check_symbol(rules, [claim("soup-01", "frontClaims", "en-CA", "Low in sodium")])
    assert found["decision"] == "error" and "17%" in found["explanation"]
    assert "Once the symbol is added" in found["explanation"]
    assert "FDR B.01.350(1)(b)" in {c["reference"] for c in found["citations"]}


def test_claim_that_fails_and_claim_that_conflicts_are_different_errors():
    # soup-01 现在没有标志，所以只有 E2；soup-04 有钠的标志，所以还有 E3。
    for product, expected in (("soup-01", set()), ("soup-04", {("soup-04", "frontClaims", "en-CA")})):
        _, rules, _ = data(product)
        issues, to_search = checks.check_claims(rules, [claim(product, "frontClaims", "en-CA", "Low in sodium")])
        assert places(issues, "E2") == {(product, "frontClaims", "en-CA")}
        assert places(issues, "E3") == expected
        assert to_search == []
        assert all(i["citations"] for i in issues)


def test_claims_without_a_rule_are_searched_once_per_subject():
    _, rules, _ = data("soup-05")
    issues, to_search = checks.check_claims(rules, [
        claim("soup-05", "frontClaims", "en-CA", "No added sugar", "NoAddedSugars"),
        claim("soup-05", "frontClaims", "fr-CA", "Sans sucre ajouté", "NoAddedSugars"),
        claim("soup-05-page", "body", "en-CA", "about another food", "NoAddedSugars", about=False),
    ])
    assert len(places(issues, "E3")) == 2
    assert len(to_search) == 1 and len(to_search[0]["places"]) == 2


def test_claims_that_are_not_in_the_text_are_not_evidence():
    content, _, _ = data("soup-01")
    good, bad = checks.valid_claims(content, [
        claim("soup-01", "frontClaims", "en-CA", "Low in sodium"), claim("soup-01", "frontClaims", "en-CA", "Sodium-free"),
        claim("soup-99", "body", "en-CA", "Low in sodium"), claim("soup-01", "frontClaims", "en-CA", ""),
    ])
    assert (len(good), len(bad)) == (1, 3)


def test_capital_letters_do_not_hide_a_claim():
    content, _, _ = data("soup-01")
    [found], bad = checks.valid_claims(content, [claim("soup-01", "frontClaims", "en-CA", "low in SODIUM")])
    assert found["phrase"] == "Low in sodium" and bad == []  # 用文案里的写法


@pytest.mark.parametrize("certain, decision", [(True, "error"), (False, "needs_human")])  # 相当于 xUnit 的 [Theory] + [InlineData]
def test_undeclared_allergen(certain, decision):
    _, _, reports = data("bar-01")
    milk = [r for r in reports if r["source"] == "Milk"]
    issues = checks.check_allergens("bar-01", [dict(ingredient="whey powder", sources=["Milk"], certain=certain)], milk)
    assert places(issues, "E4", decision) == {("bar-01", "allergenStatement", "en-CA"), ("bar-01", "allergenStatement", "fr-CA")}


def test_allergen_missing_in_one_language_only():
    _, _, reports = data("entree-06")
    mustard = [r for r in reports if r["source"] == "Mustard"]
    issues = checks.check_allergens("entree-06", [dict(ingredient="mustard", sources=["Mustard"], certain=True)], mustard)
    assert places(issues, "E4") == {("entree-06", "allergenStatement", "fr-CA")}
    [fix] = checks.group_fixes(data("entree-06")[0], issues)
    assert checks.simple_fix(fix).endswith("Moutarde") and not checks.draft_problem(fix, checks.simple_fix(fix))


def test_source_declared_in_one_language_is_found_without_the_model():
    # 配料只写 Spices，看不出芥末；但英语声明写了 Mustard，法语没有写。
    _, _, reports = data("entree-06")
    assert places(checks.check_allergens("entree-06", [], reports), "E4") == {("entree-06", "allergenStatement", "fr-CA")}


def test_different_numbers_are_found_without_the_model():
    content, _, _ = data("bar-06")
    assert places(checks.check_languages(content, []), "E5", "needs_human") == {("bar-06-page", "body", l) for l in checks.LOCALES}
    assert checks.check_languages(data("soup-01")[0], []) == []


def test_differences_need_real_words_from_both_texts():
    content, _, _ = data("soup-01")
    invented = dict(entry="soup-01-page", field="body", english="not in the text", french="non plus", explanation="")
    assert checks.check_languages(content, [invented]) == []


OLD = "Our soup is low in sodium and ready in 5 minutes. Heat it on the stove."


@pytest.mark.parametrize("text, problem", [
    ("Our soup is ready in 5 minutes. Heat it on the stove.", ""),
    (OLD, "not changed"),
    ("Our soup is Low in Sodium! Ready in 5 minutes. Heat it on the stove.", "still there"),
    ("Our soup is ready in 6 minutes. Heat it on the stove.", "Numbers"),
    ("Our soup is ready in 5 minutes.", "Too many other words"),  # 多删了一整句
    ("Our soup is good.", "Numbers"),
    ("Our soup is wonderfully rich, light, fresh, wholesome and natural and ready in 5 minutes. Heat it on the stove.", "Too many new words"),
    ("", "empty"),
])
def test_drafts_are_checked(text, problem):
    fix = {"old": OLD, "field": "body", "locale": "en-CA", "phrases": ["low in sodium"], "sources": []}
    found = checks.draft_problem(fix, text)
    assert problem in found if problem else found == ""


def test_two_errors_in_one_field_become_one_fix():
    content, rules, _ = data("soup-04")
    issues, _ = checks.check_claims(rules, [claim("soup-04", "frontClaims", "en-CA", "Low in sodium")])
    [fix] = checks.group_fixes(content, issues)
    assert len(fix["reasons"]) == 2 and 1 <= len(fix["quotes"]) <= checks.MAX_QUOTES
    assert checks.simple_fix(fix) == ""
