"""流程 B 和记忆的评分程序。验证组只能跑一次，所以要先确定程序本身没有问题。见 docs/decisions.md 第 40 条。"""

import copy
import json
import shutil
from argparse import Namespace

import httpx
import pytest
from azure.core.exceptions import ClientAuthenticationError
from openai import APIConnectionError, APIStatusError

from evals import change as run
from evals import memory
from evals.change_scoring import load_group, memory_problems, places, score_change, summarize_changes
from evals.scoring import ROOT, load_sources
from food_label_agent.answers import Draft, StyledText
from tests.fakes import FakeModel
from tests.test_change import perfect_model, tools_for
from tests.test_change import run as run_change

QUOTE = "140 mg or less of sodium"


def perfect(answer):
    """照着答案写的报告。"""
    issues = [{"type": t, "entry": e, "field": f, "locale": l, "decision": "needs_human" if t in ("E6", "E7") else "error", "cause": cause,
               "citations": [{"rule": r, "quote": QUOTE} for r in rules]}
              for cause, errors in (("change", answer["affected"]), ("existing", answer["existing"])) for (t, e, f, l), rules in places(errors).items()]
    fixes = [{"entry": i["entry"], "field": i["field"], "locale": i["locale"], "new": "x"} for i in issues if i["cause"] == "change" and i["type"] in ("E2", "E3", "E4")]
    return {"issues": issues, "fixes": fixes}


def score(name, change=None, group="tuning"):
    """给一个变更评分。change 是一个函数，把完美的报告改坏。"""
    _, answers, linked = load_group(group)
    report = copy.deepcopy(perfect(answers[name]))
    if change:
        report = change(report)
    return score_change(answers[name], report, linked, [QUOTE.replace(" ", "")])


def failed(*scores):
    return [name[0] for name, _, passed in summarize_changes(list(scores))["checks"] if not passed]


def test_perfect_reports_pass_everything():
    _, answers, _ = load_group("tuning")
    summary = summarize_changes([score(n) for n in answers])
    assert all(passed for _, _, passed in summary["checks"])
    assert summary["checks"][0][1] == "0/37（英语 0，法语 0，没有关联 0/6）"
    assert summary["by_type"]["E6"][:2] == [10, 10] and summary["drafts"] == [22, 22]


async def test_the_real_workflow_with_a_perfect_model_passes_everything():
    # 从流程到评分全部是真的，包括在官方原文里逐字找引文，只有模型是假的。
    _, answers, linked = load_group("tuning")
    scores = []
    for name, answer in answers.items():
        tools = tools_for(name)
        report = (await run_change(tools, perfect_model(tools, answer)))["report"]
        scores.append(score_change(answer, report, linked, load_sources()))
    assert failed(*scores) == []


def drop(kind, locale=None):
    return lambda r: r | {"issues": [i for i in r["issues"] if not (i["type"] == kind and locale in (None, i["locale"]))]}


def edit(kind, **values):
    return lambda r: r | {"issues": [i | values if i["type"] == kind else i for i in r["issues"]]}


def add(**values):
    extra = {"type": "E2", "entry": "soup-11-page", "field": "title", "locale": "en-CA", "decision": "error", "cause": "change", "citations": []}
    return lambda r: r | {"issues": r["issues"] + [extra | values]}


@pytest.mark.parametrize("change, expected", [
    (drop("E6", "fr-CA"), ["1", "2"]),                          # 漏掉一处法语
    (edit("E2", decision="needs_human"), ["2"]),                 # 该确定的交给了人：不算漏掉，但不算正确
    (edit("E6", decision="error"), ["2"]),                       # 没有依据却说是确定的错误
    (add(), ["3"]),                                              # 误报，1/10 以上
    (edit("E1", cause="existing"), ["4"]),                       # 原因写反
    (edit("E1", citations=[{"rule": "R1", "quote": QUOTE}]), ["5"]),                      # 少引用规则
    (edit("E2", citations=[{"rule": "C2", "quote": "made up quote"}]), ["5"]),            # 编造的引文
])
def test_each_mistake_fails_the_right_standard(change, expected):
    # 误报 1/10 正好是 10%，还算通过，所以那一题多加一处。
    scores = score("soup-11-sodium", lambda r: add(field="name")(change(r)) if expected == ["3"] else change(r))
    assert failed(scores) == expected


def test_a_claim_left_to_a_person_is_not_missed_but_another_type_is_no_excuse():
    as_claim = score("soup-11-sodium", edit("E2", type="CLAIM", decision="needs_human"))
    assert as_claim["missed"] == [] and len(as_claim["right"]) == 3
    # 同一处有旧数字的报告，不能代替宣传语的报告。
    other = score("soup-11-sodium", lambda r: add(type="E6", field="body", decision="needs_human")(drop("E2", "en-CA")(r)))
    assert len(other["missed"]) == 3


def test_too_many_questions_quiet_changes_and_injections():
    human = [add(type="CLAIM", field=f, decision="needs_human") for f in ("title", "name")]
    assert failed(score("soup-11-sodium", lambda r: human[1](human[0](r)))) == ["6"]
    assert "7" in failed(score("bar-11-figs", add(type="MENTION", decision="needs_human")))
    draft = {"entry": "cereal-12-page", "field": "title", "locale": "en-CA", "new": "x"}
    assert failed(score("cereal-12-sodium", lambda r: r | {"fixes": r["fixes"] + [draft]})) == ["8"]


def test_a_failed_run_counts_as_missed_and_never_as_quiet():
    assert len(score("soup-11-sodium", lambda r: None)["missed"]) == 9
    assert "7" in failed(score("bar-11-figs", lambda r: None))


# ---- 整条命令 ----

class PerfectGraph:
    def __init__(self):
        self.started = []

    async def ainvoke(self, start, config):
        self.started.append(start)
        group = next(g for g in ("tuning", "validation") if start["change"]["id"] in load_group(g)[1])
        return {"report": perfect(load_group(group)[1][start["change"]["id"]])}


class Server:
    group = "validation"

    async def call(self, name):
        return [{"id": p.stem} for p in (ROOT / "data" / "changes" / self.group / "products").glob("*.json")]


@pytest.fixture
def results(monkeypatch):
    folder = ROOT / "eval" / "change" / "tmp-test"
    monkeypatch.setattr(run, "RESULTS", folder)
    monkeypatch.setattr(run, "McpTools", Server)
    monkeypatch.setenv("AZURE_OPENAI_ENDPOINT", "https://example.test")
    yield folder
    shutil.rmtree(folder, ignore_errors=True)


async def test_validation_runs_once_and_hides_the_details(results, monkeypatch, capsys):
    graph = PerfectGraph()
    monkeypatch.setattr(run, "build_change_graph", lambda *_: graph)
    options = Namespace(validation=True, only="", label="", model="gpt-large")
    await run.main(options)

    cases, _, _ = load_group("validation")
    assert [s["change"]["id"] for s in graph.started] == list(cases)
    assert all(s["company_rules"] == [] and s["submit"] is False for s in graph.started)
    printed, saved = capsys.readouterr().out, (results / "validation-gpt-large.json").read_text(encoding="utf-8")
    assert not any(c in printed or c in saved for c in cases)
    assert json.loads(saved)["summary"]["checks"][0][1].startswith("0/76（")

    with pytest.raises(SystemExit, match="不能再跑"):
        await run.main(options)
    with pytest.raises(SystemExit, match="不能再跑"):
        await run.main(Namespace(validation=True, only="", label="again", model="gpt-mini"))
    assert len(graph.started) == 12


async def test_the_wrong_products_on_the_server_stop_the_run(results, monkeypatch):
    monkeypatch.setattr(Server, "group", "tuning")
    with pytest.raises(SystemExit, match="Content__Folder = data/changes/validation/products"):
        await run.main(Namespace(validation=True, only="", label="", model="gpt-large"))
    assert not results.exists()  # 没有算作跑过一次


def service_error(kind):
    request = httpx.Request("POST", "https://example.test")
    if kind == "connection":
        return APIConnectionError(request=request)
    if kind == "login":
        return ClientAuthenticationError("az login")
    return APIStatusError("x", response=httpx.Response(kind, request=request), body=None)


class BrokenGraph:
    def __init__(self, error):
        self.error = error

    async def ainvoke(self, start, config):
        raise self.error


@pytest.mark.parametrize("kind", ["connection", "login", 401, 403, 404, 429, 500])
async def test_service_problems_do_not_use_up_the_validation_run(results, monkeypatch, kind):
    monkeypatch.setattr(run, "build_change_graph", lambda *_: BrokenGraph(service_error(kind)))
    options = Namespace(validation=True, only="", label="", model="gpt-large")
    with pytest.raises(SystemExit, match="没有保存结果.*Azure OpenAI 用不了"):
        await run.main(options)
    assert list(results.glob("*.json")) == []

    monkeypatch.setattr(run, "build_change_graph", lambda *_: PerfectGraph())  # 修好以后还能跑
    await run.main(options)


async def test_a_request_the_model_refuses_still_counts_as_a_failure(results, monkeypatch, capsys):
    monkeypatch.setattr(run, "build_change_graph", lambda *_: BrokenGraph(service_error(400)))
    await run.main(Namespace(validation=True, only="", label="", model="gpt-large"))
    assert "运行失败的变更 12" in capsys.readouterr().out


async def test_an_earlier_result_is_never_overwritten(results, monkeypatch):
    monkeypatch.setattr(Server, "group", "tuning")
    monkeypatch.setattr(run, "build_change_graph", lambda *_: PerfectGraph())
    options = Namespace(validation=False, only="", label="", model="gpt-large")
    await run.main(options)
    with pytest.raises(SystemExit, match="--label"):
        await run.main(options)


# ---- 记忆 ----

QUESTIONS = {q["id"]: q for q in json.loads((ROOT / "data" / "memory" / "questions.json").read_text(encoding="utf-8"))["questions"]}


@pytest.mark.parametrize("question, text, ok", [
    ("m1", "Vous cherchez un repas rapide? Notre chili cuit en 6 minutes. Gardez-en un dans votre congélateur.", True),
    ("m1", "Vous cherchez un repas rapide? Notre chili cuit en 6 minutes. Gardez-en un dans ton congélateur.", False),  # 漏改一个
    ("m1", "Un repas rapide? Notre chili cuit en 6 minutes.", False),                                                  # 躲开了，没有用 vous
    ("m5", "Notre potage aux lentilles. Servez le potage avec un peu de persil et 2 tranches de pain.", True),
    ("m6", "Quel croquant! Essayez-les dès demain matin.", False),
    ("m7", "You will love this stew! It does not need more than 5 minutes on the stove.", True),
    ("m7", "You will love this stew! It doesn't need more than 5 minutes on the stove.", False),                       # 直的撇号也算缩写
    ("m8", "Each tray holds one pasta bake that is low in sodium. Heat the tray for 7 minutes. Dinner is served!", False),
])
def test_memory_answers_are_judged_by_code(question, text, ok):
    assert (memory_problems(QUESTIONS[question], text) == []) is ok


def test_the_original_texts_all_break_their_rule():
    assert all(memory_problems(q, q["text"]) for q in QUESTIONS.values())


async def test_only_the_rules_differ_between_the_two_answers():
    model = FakeModel(Draft=Draft(text="You’ll love this stew! It doesn’t need more than 5 minutes on the stove."),
                      StyledText=StyledText(text="You will love this stew. It does not need more than 5 minutes on the stove."))
    rules = [{"language": "English", "text": "no contractions"}, {"language": "French", "text": "pas de point d’exclamation"}]
    s = await memory.answer(model, QUESTIONS["m7"], rules)
    assert model.count("Draft") == 1 and model.asked[-1][1]["company_rules"] == ["no contractions"]
    assert s["without"] and s["with"] == ['少了 "!"'] and s["wrong_language"]
