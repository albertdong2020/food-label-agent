"""LangGraph 流程 A，见 docs/05-agent-design.md 第 2 节。

LangGraph 的三个概念：
- state：一个 dict，记录到目前为止的全部结果。
- node：一个函数，读 state，只返回自己改了的那几项，LangGraph 把它们合并回去。
- edge：下一步去哪个 node。条件 edge 是一个返回 node 名字的函数。
"""

import operator
from typing import Annotated, TypedDict, get_args

from langgraph.graph import END, START, StateGraph
from langgraph.types import interrupt

from . import checks, prompts
from .answers import Allergens, AllergenSource, Claims, Differences, Draft, EvidenceStep

MAX_SEARCHES = 1  # 实验结果：换说法再查没有多找到，见 docs/decisions.md 第 33 条
MAX_DRAFTS = 2    # 第一次，加上重写 1 次
WAITING = ("Pending", "Applying", "Undoing")


class State(TypedDict, total=False):
    product_id: str
    submit: bool  # False：只写草稿，不提建议。eval 用。
    content: dict
    rules: dict
    to_search: list
    # 三条分支同时加问题。Annotated 里的 operator.add 告诉 LangGraph：把列表接起来，不要互相覆盖。
    issues: Annotated[list, operator.add]
    fixes: list
    report: dict


async def evidence_step(tools, model, item, max_searches=MAX_SEARCHES):
    """为一句宣传语找官方依据，只走一步。返回（更新后的 item，引文）；引文是 None 表示还要再查。

    单独放在外面，是因为检索实验（evals/evidence.py）也用它，保证测的就是 agent 真正的做法。
    """
    left = max_searches - len(item["queries"])
    step = await model.ask(prompts.EVIDENCE, {
        "claim": item["phrase"], "subject": item["subject"], "searches_left": left,
        "earlier_queries": item["queries"], "passages": item["passages"],
    }, EvidenceStep)

    if step.action == "search" and left > 0 and step.query.strip():
        found = await tools.call("search_regulations", query=step.query, language=step.language)
        known = {p["quote"] for p in item["passages"]}
        item = item | {  # dict 的 | 相当于 C# 的 with：复制一份，换掉几项
            "queries": item["queries"] + [step.query],
            "passages": item["passages"] + [p for p in found if p["quote"] not in known],
        }
        return item, None

    quote = step.quote.strip()
    source = next((p for p in item["passages"] if quote in p["quote"]), None) if len(quote) >= checks.MIN_QUOTE else None
    if source is None or step.action != "quote":
        return item, []
    return item, [{"rule": "", "reference": source["reference"], "quote": quote, "url": source["url"]}]


def build_graph(tools, model, checkpointer=None):
    """tools 和 model 从外面传进来（就是依赖注入），测试时换成假的。"""

    async def load(state):
        product_id = state["product_id"]
        return {
            "content": await tools.call("get_product_content", productId=product_id),
            "rules": await tools.call("check_label_rules", productId=product_id),
        }

    # ---- 分支 1：宣传语 ----

    async def find_claims(state):
        content = state["content"]
        answer = await model.ask(prompts.CLAIMS, {"product": content["product"]["name"], "texts": checks.texts(content)}, Claims)
        claims, invalid = checks.valid_claims(content, [c.model_dump() for c in answer.claims])
        issues, to_search = checks.check_claims(state["rules"], claims)
        issues += checks.check_symbol(state["rules"], claims)
        # 原话对不上的不能当作证据，但也不悄悄丢掉。
        issues += [checks.issue("CLAIM", c["entry"], c["field"], c["locale"], "needs_human", f"模型说有 \"{c['phrase']}\"，但文案里找不到") for c in invalid]
        return {"issues": issues, "to_search": to_search}

    def after_claims(state):
        return "find_evidence" if state["to_search"] else "claims_done"

    async def find_evidence(state):
        """每次只走一步：查一次，或者给出结论。没查完就由 after_claims 再绕回来。"""
        item, rest = state["to_search"][0], state["to_search"][1:]
        item, citations = await evidence_step(tools, model, item)
        if citations is None:
            return {"to_search": [item] + rest}

        why = "代码没有这条规则，请对照原文判断" if citations else f"查了 {len(item['queries'])} 次，没有找到官方依据"
        return {"to_search": rest, "issues": [
            checks.issue("CLAIM", *place, "needs_human", f"\"{item['phrase']}\"：{why}", item["phrase"], citations) for place in item["places"]]}

    # ---- 分支 2：过敏原 ----

    async def find_allergens(state):
        product = state["content"]["product"]
        answer = await model.ask(prompts.ALLERGENS, {"ingredients": product["ingredients"]}, Allergens)
        listed = " ".join(product["ingredients"].values()).lower()
        ingredients = [i.model_dump() for i in answer.ingredients if i.ingredient.strip() and i.ingredient.lower() in listed]
        # 每种来源都查，不只查模型说的：一种语言写了、另一种没写，不用模型也能发现。
        reports = await tools.call("check_allergen_sources", productId=product["id"], sources=list(get_args(AllergenSource)))
        return {"issues": checks.check_allergens(product["id"], ingredients, reports)}

    # ---- 分支 3：英法是否一致 ----

    async def compare_languages(state):
        answer = await model.ask(prompts.LANGUAGES, {"texts": checks.texts(state["content"])}, Differences)
        return {"issues": checks.check_languages(state["content"], [d.model_dump() for d in answer.differences])}

    # ---- 汇合 ----

    async def collect(state):
        return {"fixes": checks.group_fixes(state["content"], checks.unique(state["issues"]))}

    def unfinished(fix):
        return fix["new"] is None and fix["attempts"] < MAX_DRAFTS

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
                proposal = await tools.call("propose_change", entryId=fix["entry"], field=fix["field"], locale=fix["locale"],
                                            newValue=fix["new"], reason="；".join(fix["reasons"])[:1000], quotes=fix["quotes"])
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
                if proposal["status"] == "Rejected" and proposal["note"] and not fix["revised"]:
                    # 只重写一次，免得和人来回争论。
                    fix = fix | {"new": None, "attempts": 0, "problem": "", "feedback": proposal["note"], "proposal_id": None, "revised": True}
            fixes.append(fix)
        return {"fixes": fixes}

    def after_decisions(state):
        if any(unfinished(f) for f in state["fixes"]):
            return "write_drafts"
        return "wait_for_person" if any(f["status"] in WAITING for f in state["fixes"]) else "finish"

    async def finish(state):
        return {"report": {
            "product_id": state["product_id"],
            "issues": checks.unique(state["issues"]),
            "fixes": state["fixes"],
            # server 列出的最后一项是过敏原和英法一致，这个流程已经查过了。
            "not_checked": [n for n in state["rules"]["notChecked"] if not n.startswith("过敏原")],
        }}

    graph = StateGraph(State)
    for node in (load, find_claims, find_evidence, find_allergens, compare_languages, collect, write_drafts, propose, wait_for_person, read_decisions, finish):
        graph.add_node(node.__name__, node)
    graph.add_node("claims_done", lambda state: {})  # 只用来等分支 1 查完

    graph.add_edge(START, "load")
    for branch in ("find_claims", "find_allergens", "compare_languages"):  # 三条分支同时跑
        graph.add_edge("load", branch)
    graph.add_conditional_edges("find_claims", after_claims, ["find_evidence", "claims_done"])
    graph.add_conditional_edges("find_evidence", after_claims, ["find_evidence", "claims_done"])
    graph.add_edge(["claims_done", "find_allergens", "compare_languages"], "collect")  # 三条都到了才继续
    graph.add_edge("collect", "write_drafts")
    graph.add_conditional_edges("write_drafts", after_drafts, ["write_drafts", "propose", "finish"])
    graph.add_edge("propose", "wait_for_person")
    graph.add_edge("wait_for_person", "read_decisions")
    graph.add_conditional_edges("read_decisions", after_decisions, ["write_drafts", "wait_for_person", "finish"])
    graph.add_edge("finish", END)
    return graph.compile(checkpointer=checkpointer)
