"""评分程序自己的测试：该给的分给，不该给的不给。"""

import copy

from evals.run import review_all
from evals.scoring import expected_places, load_answers, load_sources, score_product, summarize
from food_label_agent.graph import build_graph
from food_label_agent.model import Budget
from food_label_agent.tools import ToolError
from tests.fakes import SOUP_01_CLAIMS, FakeModel, FakeTools, good_draft

ANSWERS, SOURCES = load_answers(), load_sources()
ALL = {place for a in ANSWERS.values() for place in expected_places(a)}


async def soup_01_report():
    graph = build_graph(FakeTools("soup-01"), FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft))
    return (await graph.ainvoke({"product_id": "soup-01", "submit": False, "issues": []}))["report"]


def score(report, product="soup-01"):
    return score_product(ANSWERS[product], report, ALL, SOURCES)


def test_number_of_places_is_the_same_as_in_the_design():
    count = lambda group: sum(len(expected_places(a)) for a in ANSWERS.values() if a["group"] == group)
    assert (count("tuning"), count("validation")) == (44, 29)


async def test_correct_report_gets_full_marks():
    s = score(await soup_01_report())
    assert (len(s["found"]), s["missed"], s["wrong"]) == (5, [], [])
    assert s["citations_ok"] == s["citations_total"] == 5
    assert all(passed for _, _, passed in summarize([s])["checks"])


async def test_missed_wrong_and_invented_are_punished():
    report = await soup_01_report()
    missing = copy.deepcopy(report)
    missing["issues"].pop(0)
    assert len(score(missing)["missed"]) == 1

    wrong = copy.deepcopy(report)
    wrong["issues"].append(wrong["issues"][0] | {"field": "title", "entry": "soup-01-page"})
    assert len(score(wrong)["wrong"]) == 1

    # 几个问题共用同一个引文对象，所以换成新的，不直接改它。
    for change in ({"quote": "140 g or less of sodium"}, {"rule": "C1"}):
        changed = copy.deepcopy(report)
        changed["issues"][0]["citations"] = [c | change for c in changed["issues"][0]["citations"]]
        assert score(changed)["citations_ok"] == 4


def test_failed_run_counts_as_missing_everything():
    s = score(None)
    assert len(s["missed"]) == 5 and s["failed"]


def test_unsure_allergen_is_not_found_but_also_not_missed():
    issue = {"type": "E4", "entry": "bar-01", "field": "allergenStatement", "decision": "needs_human", "citations": []}
    s = score({"issues": [issue | {"locale": "en-CA"}], "fixes": []}, "bar-01")
    assert (len(s["found"]), s["allergens_missed"], s["needs_human"]) == (0, 1, 1)  # 法语那一处才是真的漏掉


def test_language_difference_is_reported_by_asking_a_person():
    issues = [{"type": "E5", "entry": "bar-06-page", "field": "body", "locale": l, "decision": "needs_human", "citations": []} for l in ("en-CA", "fr-CA")]
    s = score({"issues": issues, "fixes": []}, "bar-06")
    assert (len(s["found"]), s["needs_human"]) == (2, 0)


async def test_temporary_tool_error_is_tried_again():
    class UnstableTools(FakeTools):
        async def call(self, name, **arguments):
            if name == "check_label_rules" and "check_label_rules" not in self.names():
                self.calls.append((name, arguments))
                raise ToolError("connection lost")
            return await super().call(name, **arguments)
    done = []
    await review_all(["soup-01"], build_graph(UnstableTools("soup-01"), FakeModel()), Budget(), lambda *a: done.append(a))
    assert done[0][2] is not None and done[0][3] == ""


async def test_one_failing_product_does_not_stop_the_others():
    class BrokenModel(FakeModel):
        async def ask(self, *_):
            raise ValueError("bad answer")
    done = []
    await review_all(["soup-01", "soup-01"], build_graph(FakeTools("soup-01"), BrokenModel()), Budget(), lambda *a: done.append(a))
    assert [(d[2], "bad answer" in d[3]) for d in done] == [(None, True), (None, True)]
