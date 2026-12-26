"""起草修改、代码检查、提建议、等人批准。流程 A 和流程 B 共用。

state 里要有 fixes（checks.group_fixes 的结果）、submit 和 company_rules，图里要有一个叫 finish 的 node。
company_rules 是人确认过的公司规定：开始时传了就用传入的（eval 这样做），没传就向 server 要。
"""

import re
from collections import Counter

from langgraph.types import interrupt

from . import checks, prompts
from .answers import Draft, RuleSuggestion, StyledText
from .tools import ToolError

MAX_DRAFTS = 2  # 第一次，加上重写 1 次
WAITING = ("Pending", "Applying", "Undoing")
MAX_STYLE_WORDS = 12  # 我们自己定的，不是官方规则


def unfinished(fix):
    return fix["new"] is None and fix["attempts"] < MAX_DRAFTS


def rules_for(fix, rules):
    """这段文字要照着写的规定。按语言挑选；正面宣传语和过敏原声明由代码写，不调整。"""
    if fix["field"] in ("frontClaims", "allergenStatement"):
        return []
    language = "English" if fix["locale"] == checks.EN else "French"
    return [r["text"] for r in rules if r["language"] in (language, "Both")]


def style_problem(before, after, removed):
    """按规定调整后不合格的原因；空字符串表示合格。before 是已经删掉宣传语的草稿。"""
    if not after.strip():
        return "The text is empty."
    if checks.numbers(before) != checks.numbers(after):
        return "Numbers were changed."
    for phrase in removed:
        if phrase.lower() in after.lower():
            return f"The phrase came back: {phrase}"
    old, new = (Counter(re.findall(r"\w+", t.lower())) for t in (before, after))
    for name, words in (("new", new - old), ("removed", old - new)):
        if words.total() > MAX_STYLE_WORDS:
            return f"Too many {name} words: {', '.join(words)}"
    return ""


async def apply_rules(model, text, locale, removed, rules):
    """按公司规定调整一段草稿，最多试 2 次。返回（文字，没做到的原因）；做不到就还是原来的草稿。

    单独放在外面，是因为记忆的 eval 也用它，保证测的就是 agent 真正的做法。
    """
    problem = ""
    for _ in range(MAX_DRAFTS):
        answer = await model.ask(prompts.COMPANY_STYLE, {
            "text": text, "language": locale, "company_rules": rules, "removed": removed, "previous_problem": problem}, StyledText)
        problem = style_problem(text, answer.text.strip(), removed)
        if not problem:
            return answer.text.strip(), ""
    return text, problem


def add_approval(graph, tools, model, after):
    """把这几步加进图里，接在 after 这个 node 后面。"""

    async def load_rules(state):
        # 没有要改的就不用问。传了空列表也算传过，所以要和 None 比较。
        if state.get("company_rules") is not None or not state["fixes"]:
            return {}
        return {"company_rules": await tools.call("get_company_rules")}

    async def write_drafts(state):
        """给还没有合格草稿的位置各写一次，写完马上由代码检查。"""
        fixes = []
        for fix in state["fixes"]:
            if unfinished(fix):
                text = None if fix["feedback"] else checks.simple_fix(fix)
                if text is None:
                    draft = await model.ask(prompts.DRAFT, {
                        "text": fix["old"], "language": fix["locale"], "remove": fix["phrases"], "must_name": fix["sources"],
                        "feedback": fix["feedback"], "previous_problem": fix["problem"],
                    }, Draft)
                    text = draft.text.strip()
                problem = checks.draft_problem(fix, text)
                fix = fix | {"new": None if problem else text, "problem": problem, "attempts": fix["attempts"] + 1}
                # 人刚说的规定还没有确认，也先用在他拒绝的这一条上，但不会用在别处。
                rules = rules_for(fix, state.get("company_rules") or []) + fix.get("own_rules", [])
                if not problem and rules:
                    styled, style = await apply_rules(model, text, fix["locale"], fix["phrases"], list(dict.fromkeys(rules)))
                    fix = fix | {"new": styled, "style_problem": style}
            fixes.append(fix)
        return {"fixes": fixes}

    def after_drafts(state):
        if any(unfinished(f) for f in state["fixes"]):
            return "write_drafts"
        ready = any(f["new"] is not None and not f["proposal_id"] for f in state["fixes"])
        return "propose" if ready and state.get("submit", True) else "finish"

    async def propose(state):
        """交给 server。引文找不到、数字字段等，server 会再检查一遍并拒绝。"""
        fixes = []
        for fix in state["fixes"]:
            if fix["new"] is not None and not fix["proposal_id"]:
                reasons = fix["reasons"] + (["Note: the draft could not be adjusted to the company rules, so a person should edit it"] if fix.get("style_problem") else [])
                proposal = await tools.call("propose_change", entryId=fix["entry"], field=fix["field"], locale=fix["locale"],
                                            newValue=fix["new"], reason="; ".join(reasons)[:1000], quotes=fix["quotes"])
                fix = fix | {"proposal_id": proposal["id"], "status": proposal["status"]}
            fixes.append(fix)
        return {"fixes": fixes}

    async def wait_for_person(state):
        # interrupt 会存好进度并停下，程序可以关掉。恢复时这个函数从头再跑一次，
        # 所以它前面不能有会产生影响的动作；提建议放在上一个 node，就是这个原因。
        interrupt([f["proposal_id"] for f in state["fixes"] if f["status"] in WAITING])
        return {}

    async def read_decisions(state):
        """自己向 server 查状态，不相信恢复时别人告诉它的话。"""
        fixes = []
        for fix in state["fixes"]:
            if fix["status"] in WAITING:
                proposal = await tools.call("get_proposal", proposalId=fix["proposal_id"])
                fix = fix | {"status": proposal["status"]}
                if proposal["status"] == "Rejected" and proposal["note"]:
                    fix = fix | {"rejected": {"id": fix["proposal_id"], "note": proposal["note"]}}  # 留给下一步看是不是长期规定
                if proposal["status"] == "Rejected" and proposal["note"] and not fix["revised"]:
                    # 只重写一次，免得和人来回争论。
                    fix = fix | {"new": None, "attempts": 0, "problem": "", "feedback": proposal["note"], "proposal_id": None, "revised": True}
            fixes.append(fix)
        return {"fixes": fixes}

    async def learn_rules(state):
        """从人写的拒绝原因里找长期规定，提成候选。要人确认以后，才会用到别的草稿上。"""
        fixes = []
        for fix in state["fixes"]:
            if rejected := fix.get("rejected"):
                found = await model.ask(prompts.FIND_RULE, {"reason": rejected["note"], "draft_language": fix["locale"]}, RuleSuggestion)
                fix = fix | {"rejected": None}
                # 原话对不上的不要；server 会再核对一遍。
                if found.is_lasting_rule and found.text.strip() and found.quote.strip() and found.quote.strip() in rejected["note"]:
                    try:
                        rule = await tools.call("propose_company_rule", proposalId=rejected["id"], quote=found.quote.strip(),
                                                language=found.language, text=found.text.strip())
                    except ToolError:  # 太长、太多等：记不下来，但不影响改这条草稿
                        rule = None
                    if rule:
                        fix = fix | {"suggested_rule": {"id": rule["id"], "text": rule["text"], "status": rule["status"]}}
                        if rules_for(fix, [rule]) and fix["new"] is None:
                            # 整段的措辞要改，超出第一步允许的改动，所以交给第二步做。
                            fix = fix | {"own_rules": [rule["text"]], "feedback": ""}
            fixes.append(fix)
        return {"fixes": fixes}

    def after_decisions(state):
        if any(unfinished(f) for f in state["fixes"]):
            return "write_drafts"
        return "wait_for_person" if any(f["status"] in WAITING for f in state["fixes"]) else "finish"

    for node in (load_rules, write_drafts, propose, wait_for_person, read_decisions, learn_rules):
        graph.add_node(node.__name__, node)
    graph.add_edge(after, "load_rules")
    graph.add_edge("load_rules", "write_drafts")
    graph.add_conditional_edges("write_drafts", after_drafts, ["write_drafts", "propose", "finish"])
    graph.add_edge("propose", "wait_for_person")
    graph.add_edge("wait_for_person", "read_decisions")
    graph.add_edge("read_decisions", "learn_rules")
    graph.add_conditional_edges("learn_rules", after_decisions, ["write_drafts", "wait_for_person", "finish"])
