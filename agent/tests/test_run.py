"""把整条 eval 命令跑一遍，只有流程是假的。验证组只能跑一次，所以要先确定程序本身没有问题。"""

import json
import shutil
from argparse import Namespace

import pytest

from evals import run
from evals.scoring import ROOT, expected_places, load_answers


class PerfectGraph:
    """照着答案回答，只漏掉第一个有错误的产品。"""

    def __init__(self):
        self.asked, self.skipped = [], False

    async def ainvoke(self, start, config):
        product = start["product_id"]
        self.asked.append(product)
        places = expected_places(load_answers()[product])
        if places and not self.skipped:
            self.skipped, places = True, {}
        issues = [{"type": t, "entry": e, "field": f, "locale": l, "decision": "needs_human" if t == "E5" else "error",
                   "citations": [{"rule": r, "quote": "140 mg or less of sodium"} for r in rules]} for (t, e, f, l), rules in places.items()]
        return {"report": {"issues": issues, "fixes": []}}


@pytest.fixture
def results(monkeypatch):
    folder = ROOT / "eval" / "agent" / "tmp-test"
    monkeypatch.setattr(run, "RESULTS", folder)
    monkeypatch.setenv("AZURE_OPENAI_ENDPOINT", "https://example.test")
    yield folder
    shutil.rmtree(folder, ignore_errors=True)


async def test_validation_runs_once_and_hides_the_details(results, monkeypatch, capsys):
    graph = PerfectGraph()
    monkeypatch.setattr(run, "build_graph", lambda *_: graph)
    options = Namespace(validation=True, only="", label="", model="gpt-large")
    await run.main(options)

    answers = load_answers()
    assert len(graph.asked) == 16 and all(answers[p]["group"] == "validation" for p in graph.asked)
    printed, saved = capsys.readouterr().out, (results / "validation-gpt-large.json").read_text(encoding="utf-8")
    assert not any(p in printed or p in saved for p in answers)  # 看不出是哪个产品错了
    assert "漏掉  " not in printed and json.loads(saved)["summary"]["products"] == 16

    with pytest.raises(SystemExit, match="不能再跑"):
        await run.main(options)
    assert len(graph.asked) == 16
