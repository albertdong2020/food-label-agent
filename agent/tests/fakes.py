"""假的模型和假的工具。样本来自真正的 server，由 .NET 的 AgentFixtureTests 保证一致。"""

import asyncio
import json
import re
from pathlib import Path
from types import SimpleNamespace

from food_label_agent.answers import Allergens, Claims, Differences, Draft, EvidenceStep, Mentions, NoticeIngredient, NoticeReading, NoticeValue, RuleSuggestion, Statements
from food_label_agent.tools import ToolError

FIXTURES = Path(__file__).parent / "fixtures"
PASSAGE = {"reference": "Claims table, item 40", "url": "https://example.test", "context": "", "similarity": 0.7,
           "quote": "No added sugars: the food contains no added sugars and no ingredients that contain added sugars."}


class FakeTools:
    def __init__(self, product_id):
        self.data = json.loads((FIXTURES / f"{product_id}.json").read_text(encoding="utf-8"))
        self.calls, self.proposals = [], {}
        self.passages = [PASSAGE]
        self.rules = []  # 公司规定，包括等待确认的

    def names(self):
        return [name for name, _ in self.calls]

    async def call(self, name, **arguments):
        self.calls.append((name, arguments))
        match name:  # 相当于 C# 的 switch
            case "check_allergen_sources":
                return [r for r in self.data[name] if r["source"] in arguments["sources"]]
            case "search_regulations":
                return self.passages
            case "propose_change":
                same = next((p for p in self.proposals.values() if p["arguments"] == arguments and p["status"] == "Pending"), None)
                if same:
                    return same
                proposal = {"id": f"p{len(self.proposals) + 1}", "status": "Pending", "note": None, "arguments": arguments}
                self.proposals[proposal["id"]] = proposal
                return proposal
            case "get_proposal":
                return self.proposals[arguments["proposalId"]]
            case "get_company_rules":
                return [{k: r[k] for k in ("id", "language", "text")} for r in self.rules if r["status"] == "Approved"]
            case "propose_company_rule":
                source = self.proposals[arguments["proposalId"]]
                if source["status"] != "Rejected" or arguments["quote"] not in (source["note"] or ""):
                    raise ToolError("来源不对")
                rule = {"id": f"r{len(self.rules) + 1}", "status": "Pending", "language": arguments["language"], "text": arguments["text"]}
                self.rules.append(rule)
                return rule
            case "check_notice":
                return {"isNotice": arguments["reading"]["notice"], "text": arguments["notice"]}
            case "get_source_versions":
                return [{"reference": r, "summary": f"Version of {r}"} for r in arguments["references"]]
            case _ if name in self.data:
                return self.data[name]
        raise ToolError(f"没有这个工具：{name}")

    def decide(self, status, note=None):
        """像人一样处理所有等待中的建议。"""
        for proposal in self.proposals.values():
            if proposal["status"] == "Pending":
                proposal.update(status=status, note=note)


class FakeModel:
    """按回答的类型返回准备好的答案。答案是列表时，每次用一个，最后一个一直重复用。"""

    def __init__(self, **answers):
        self.answers = {"Claims": Claims(claims=[]), "Allergens": Allergens(ingredients=[]), "Differences": Differences(differences=[]),
                        "RuleSuggestion": RuleSuggestion(is_lasting_rule=False, quote="", language="Both", text="")} | answers
        self.asked = []

    def count(self, name):
        return sum(1 for n, _ in self.asked if n == name)

    async def ask(self, instructions, data, answer_type):
        name = answer_type.__name__
        self.asked.append((name, data))
        answer = self.answers[name]
        if callable(answer):
            return answer(data)
        if isinstance(answer, list):
            return answer.pop(0) if len(answer) > 1 else answer[0]
        return answer


class FakeClient:
    """假的 OpenAI client，回答由 model 决定，每次用 100 token。给 HTTP 服务的测试用，走的是真正的 AzureModel。"""

    def __init__(self, model, delay=0):
        self.model, self.delay, self.responses = model, delay, self  # client.responses.parse(...)
        self.started = 0

    async def parse(self, *, input, text_format, **_):
        self.started += 1
        await asyncio.sleep(self.delay)
        answer = await self.model.ask("", json.loads(input), text_format)
        return SimpleNamespace(usage=SimpleNamespace(input_tokens=70, output_tokens=30), output_parsed=answer, status="completed")


def soup_08_model():
    """soup-08 的钠升高时，找出全部"低钠"的说法，草稿只删掉它们。拒绝后重写时，再加上几个字。"""
    pattern = re.compile(r"low in sodium|faible teneur en sodium", re.IGNORECASE)

    def claims(data):
        return Claims(claims=[claim(t["entry"], t["field"], t["locale"], m.group()) for t in data["texts"] for m in pattern.finditer(t["text"])])

    def draft(data):
        text = data["text"]
        for phrase in data["remove"]:
            text = text.replace(phrase, "")
        return Draft(text=text + (" Bon appétit." if data["feedback"] else ""))

    def notice(data):
        """只认得测试里的通知和 data/sample-notices.json 的那种写法。"""
        text = data["message"]
        product, sodium, basis, added = (re.search(p, text) for p in (
            r"Garden vegetable soup|Apple cinnamon oat bar|Cocoa rice puffs", r"sodium goes from (\d+) mg to (\d+) mg",
            r"(?i)per (\d+ \w+ )?serving", r"(?:We also add|The new recipe adds) (\w+)"))
        if not sodium and not added:
            return NoticeReading(notice=False, products=[], values=[], ingredients=[], others=[])
        return NoticeReading(notice=True, products=[product[0]], others=[],
                             values=[NoticeValue(nutrient="Sodium", old=sodium[1], new=sodium[2], basis="PerServing", stated=basis[0], quote=sodium[0])] if sodium else [],
                             ingredients=[NoticeIngredient(action="Add", name=added[1], quote=added[0])] if added else [])

    def allergens(data):
        """只认得 whey：来自牛奶，名称里却没有写。"""
        names = [n for n in ("Whey", "Lactosérum") if n in " ".join(data["ingredients"].values())]
        return Allergens(ingredients=[{"ingredient": n, "sources": ["Milk"], "certain": True} for n in names])

    return FakeModel(Claims=claims, Allergens=allergens, Draft=draft, Mentions=Mentions(mentions=[]), Statements=Statements(statements=[]), NoticeReading=notice)


def claim(entry, field, locale, phrase, subject="LowInSodium", about=True):
    return dict(entry=entry, field=field, locale=locale, phrase=phrase, subject=subject, about_this_product=about)


SOUP_01_CLAIMS = Claims(claims=[
    claim("soup-01", "frontClaims", "en-CA", "Low in sodium"),
    claim("soup-01", "frontClaims", "fr-CA", "Faible teneur en sodium"),
    claim("soup-01-page", "body", "en-CA", "low in sodium"),
    claim("soup-01-page", "body", "fr-CA", "faible teneur en sodium"),
])


def good_draft(data):
    """像样的草稿：把那句话去掉。"""
    text = data["text"].replace("is low in sodium and ready", "is ready").replace("a une faible teneur en sodium et se prépare", "se prépare")
    return Draft(text=text)


def step(action, query="", quote="", language="en"):
    return EvidenceStep(action=action, query=query, quote=quote, language=language, explanation="")
