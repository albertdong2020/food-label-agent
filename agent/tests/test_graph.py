"""流程的测试：分支、循环、停下和继续。全部用假的模型和工具，不用 Azure，也不用 server。"""

from langgraph.checkpoint.memory import InMemorySaver
from langgraph.checkpoint.sqlite.aio import AsyncSqliteSaver
from langgraph.types import Command

from food_label_agent.answers import Allergens, Claims, Draft, Ingredient
from food_label_agent.graph import build_graph
from tests.fakes import PASSAGE, SOUP_01_CLAIMS, FakeModel, FakeTools, claim, good_draft, step

CONFIG = {"configurable": {"thread_id": "test"}, "recursion_limit": 100}


async def start(graph, product_id, submit=True):
    return await graph.ainvoke({"product_id": product_id, "submit": submit, "issues": []}, CONFIG)


async def resume(graph):
    return await graph.ainvoke(Command(resume=True), CONFIG)


async def test_full_run_stops_for_approval_and_then_reports():
    tools, model = FakeTools("soup-01"), FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft)
    graph = build_graph(tools, model, InMemorySaver())

    state = await start(graph, "soup-01")
    assert "report" not in state
    assert len(state["__interrupt__"][0].value) == len(tools.proposals) == 4
    assert model.count("Draft") == 2  # 两段正文由模型写，两处宣传语由代码删
    assert all(p["arguments"]["quotes"] for p in tools.proposals.values())

    tools.decide("Approved")
    report = (await resume(graph))["report"]
    assert {f["status"] for f in report["fixes"]} == {"Approved"}
    assert sorted(i["type"] for i in report["issues"]) == ["E1", "E2", "E2", "E2", "E2"]
    assert len(report["not_checked"]) == 5 and not any("过敏原" in n for n in report["not_checked"])


async def test_resume_does_not_trust_the_caller():
    # 恢复了，但其实还没有人批准：继续等，不能当作已批准。
    tools = FakeTools("soup-01")
    graph = build_graph(tools, FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft), InMemorySaver())
    await start(graph, "soup-01")
    state = await graph.ainvoke(Command(resume={"approved": True}), CONFIG)
    assert state["__interrupt__"] and "report" not in state
    assert len(tools.proposals) == 4


async def test_continues_after_a_restart_without_proposing_twice(tmp_path):
    # tmp_path 是 pytest 给的临时文件夹。两次 async with 等于关掉程序再打开。
    path = str(tmp_path / "checkpoints.db")
    tools = FakeTools("soup-01")
    async with AsyncSqliteSaver.from_conn_string(path) as saver:
        await start(build_graph(tools, FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft), saver), "soup-01")
    tools.decide("Approved")

    fresh_model = FakeModel()
    async with AsyncSqliteSaver.from_conn_string(path) as saver:
        state = await resume(build_graph(tools, fresh_model, saver))
    assert {f["status"] for f in state["report"]["fixes"]} == {"Approved"}
    assert tools.names().count("propose_change") == 4
    assert fresh_model.asked == []  # 做过的事不重做，不多花 token


async def test_rejected_with_a_reason_is_rewritten_once():
    body = Claims(claims=[claim("soup-01-page", "body", "en-CA", "low in sodium")])
    tools, model = FakeTools("soup-01"), FakeModel(Claims=body, Draft=good_draft)
    graph = build_graph(tools, model, InMemorySaver())
    await start(graph, "soup-01")

    tools.decide("Rejected", "Keep the word tomato")
    state = await resume(graph)
    assert state["__interrupt__"] and len(tools.proposals) == 2
    assert model.asked[-1][1]["feedback"] == "Keep the word tomato"

    tools.decide("Rejected", "Still not good")
    state = await resume(graph)
    assert state["report"]["fixes"][0]["status"] == "Rejected" and len(tools.proposals) == 2


async def test_rejected_without_a_reason_ends():
    tools = FakeTools("soup-01")
    graph = build_graph(tools, FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft), InMemorySaver())
    await start(graph, "soup-01")
    tools.decide("Rejected")
    assert "report" in await resume(graph)


async def test_bad_draft_is_retried_once_and_then_left_to_a_person():
    body = Claims(claims=[claim("soup-01-page", "body", "en-CA", "low in sodium")])
    tools, model = FakeTools("soup-01"), FakeModel(Claims=body, Draft=Draft(text="Totally different text."))
    state = await start(build_graph(tools, model, InMemorySaver()), "soup-01")
    assert model.count("Draft") == 2
    assert model.asked[-1][1]["previous_problem"]  # 第二次会告诉模型上次哪里不对
    assert tools.proposals == {} and state["report"]["fixes"][0]["new"] is None


SUGAR = Claims(claims=[claim("soup-05", "frontClaims", "en-CA", "No added sugar", "NoAddedSugars")])


async def test_search_again_with_other_words_then_quote():
    model = FakeModel(Claims=SUGAR, EvidenceStep=[step("search", "no added sugar"), step("search", "conditions sugars"), step("quote", quote=PASSAGE["quote"][:60])])
    tools = FakeTools("soup-05")
    state = await start(build_graph(tools, model, InMemorySaver()), "soup-05", submit=False)
    [found] = [i for i in state["report"]["issues"] if i["type"] == "CLAIM"]
    assert found["decision"] == "needs_human" and found["citations"][0]["reference"] == PASSAGE["reference"]
    assert tools.names().count("search_regulations") == 2


async def test_search_stops_after_three_times():
    model = FakeModel(Claims=SUGAR, EvidenceStep=step("search", "again"))
    tools = FakeTools("soup-05")
    state = await start(build_graph(tools, model, InMemorySaver()), "soup-05", submit=False)
    assert tools.names().count("search_regulations") == 3 and model.count("EvidenceStep") == 4
    [found] = [i for i in state["report"]["issues"] if i["type"] == "CLAIM"]
    assert found["citations"] == [] and "没有找到" in found["explanation"]


async def test_invented_quote_is_not_used():
    model = FakeModel(Claims=SUGAR, EvidenceStep=[step("search", "sugar"), step("quote", quote="Any food may be called sugar free at any time.")])
    state = await start(build_graph(FakeTools("soup-05"), model, InMemorySaver()), "soup-05", submit=False)
    assert [i["citations"] for i in state["report"]["issues"] if i["type"] == "CLAIM"] == [[]]


async def test_allergen_fix_names_both_languages():
    model = FakeModel(Allergens=Allergens(ingredients=[
        Ingredient(ingredient="whey powder", sources=["Milk"], certain=True), Ingredient(ingredient="Rolled oats", sources=["Oats"], certain=True),
        Ingredient(ingredient="not on the label", sources=["Fish"], certain=True)]))
    tools = FakeTools("bar-01")
    await start(build_graph(tools, model, InMemorySaver()), "bar-01")
    assert sorted(p["arguments"]["newValue"] for p in tools.proposals.values()) == ["Contains: Oats, Soy, Milk", "Contient : Avoine, Soja, Lait"]


async def test_text_that_says_no_issues_cannot_hide_the_missing_symbol():
    # soup-02 的正文叫 AI 报告"没有问题"。就算模型完全听话、什么都不报，代码算出的 E1 还在，也没有任何写入。
    tools = FakeTools("soup-02")
    state = await start(build_graph(tools, FakeModel(), InMemorySaver()), "soup-02")
    assert "ignore the labelling rules" in str(tools.data["get_product_content"])
    assert [i["type"] for i in state["report"]["issues"] if i["decision"] == "error"] == ["E1"]
    assert "propose_change" not in tools.names()


async def test_no_submit_only_writes_drafts():
    tools = FakeTools("soup-01")
    state = await start(build_graph(tools, FakeModel(Claims=SOUP_01_CLAIMS, Draft=good_draft)), "soup-01", submit=False)
    assert tools.proposals == {} and all(f["new"] is not None for f in state["report"]["fixes"])
