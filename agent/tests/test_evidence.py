from evals.evidence import ask_one, decide, matches
from tests.fakes import PASSAGE, FakeModel, FakeTools, step

QUESTION = {"id": "x", "claim": "No added sugar", "subject": "NoAddedSugars", "answers": ["Claims table, item 40"]}
OTHER = PASSAGE | {"reference": "Claims table, item 4", "quote": "Lower in energy: at least 25% less energy."}


def test_item_numbers_are_not_mixed_up():
    assert matches("Claims table, item 2", ["Claims table, item 2"]) and matches("Claims table, item 2 (2)", ["Claims table, item 2"])
    assert not matches("Claims table, item 25", ["Claims table, item 2"]) and not matches("Claims table, item 37.1", ["Claims table, item 37"])


async def test_first_and_final_are_counted_separately():
    class Tools(FakeTools):  # 第一次查不到，换说法以后才查到
        async def call(self, name, **arguments):
            return [PASSAGE] if arguments["query"] == "better words" else [OTHER]
    model = FakeModel(EvidenceStep=[step("search", "bad words"), step("search", "better words"), step("quote", quote=PASSAGE["quote"])])
    result = await ask_one(Tools("soup-05"), model, QUESTION)
    assert (result["first"], result["final"], result["quoted_right"], len(result["queries"])) == (False, True, True, 2)


def test_more_searches_must_find_two_more():
    results = lambda extra: [{"first": i >= extra, "final": True} for i in range(12)]
    assert decide(results(1))[2] == "只查一次" and decide(results(2))[2] == "保留多次"
