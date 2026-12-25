"""假的模型和假的工具。样本来自真正的 server，由 .NET 的 AgentFixtureTests 保证一致。"""

import json
from pathlib import Path

from food_label_agent.answers import Allergens, Claims, Differences, Draft, EvidenceStep, RuleSuggestion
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
