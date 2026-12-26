"""LangGraph 流程 A，见 docs/05-agent-design.md 第 2 节。

LangGraph 的三个概念：
- state：一个 dict，记录到目前为止的全部结果。
- node：一个函数，读 state，只返回自己改了的那几项，LangGraph 把它们合并回去。
- edge：下一步去哪个 node。条件 edge 是一个返回 node 名字的函数。
"""

import operator
from typing import Annotated, TypedDict, get_args

from langgraph.graph import END, START, StateGraph

from . import checks, prompts
from .answers import Allergens, AllergenSource, Claims, Differences, EvidenceStep
from .approval import add_approval

MAX_SEARCHES = 1  # 实验结果：换说法再查没有多找到，见 docs/decisions.md 第 33 条


class State(TypedDict, total=False):
    product_id: str
    submit: bool  # False：只写草稿，不提建议。eval 用。
    content: dict
    rules: dict
    to_search: list
    # 三条分支同时加问题。Annotated 里的 operator.add 告诉 LangGraph：把列表接起来，不要互相覆盖。
    issues: Annotated[list, operator.add]
    company_rules: list  # 人确认过的公司规定，见 approval.py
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
        issues += [checks.issue("CLAIM", c["entry"], c["field"], c["locale"], "needs_human", f"The model reported \"{c['phrase']}\", but the text does not contain it") for c in invalid]
        return {"issues": issues, "to_search": to_search}

    def after_claims(state):
        return "find_evidence" if state["to_search"] else "claims_done"

    async def find_evidence(state):
        """每次只走一步：查一次，或者给出结论。没查完就由 after_claims 再绕回来。"""
        item, rest = state["to_search"][0], state["to_search"][1:]
        item, citations = await evidence_step(tools, model, item)
        if citations is None:
            return {"to_search": [item] + rest}

        why = "code has no rule for this claim. Compare it with the official text" if citations else f"no official source was found (searches: {len(item['queries'])})"
        return {"to_search": rest, "issues": [
            checks.issue("CLAIM", *place, "needs_human", f"\"{item['phrase']}\": {why}", item["phrase"], citations) for place in item["places"]]}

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

    async def finish(state):
        return {"report": {
            "product_id": state["product_id"],
            "issues": checks.unique(state["issues"]),
            "fixes": state["fixes"],
            # server 把过敏原和英法一致放在 checkedElsewhere，这个流程已经查过了。
            "not_checked": state["rules"]["notChecked"],
        }}

    graph = StateGraph(State)
    for node in (load, find_claims, find_evidence, find_allergens, compare_languages, collect, finish):
        graph.add_node(node.__name__, node)
    graph.add_node("claims_done", lambda state: {})  # 只用来等分支 1 查完

    graph.add_edge(START, "load")
    for branch in ("find_claims", "find_allergens", "compare_languages"):  # 三条分支同时跑
        graph.add_edge("load", branch)
    graph.add_conditional_edges("find_claims", after_claims, ["find_evidence", "claims_done"])
    graph.add_conditional_edges("find_evidence", after_claims, ["find_evidence", "claims_done"])
    graph.add_edge(["claims_done", "find_allergens", "compare_languages"], "collect")  # 三条都到了才继续
    add_approval(graph, tools, model, after="collect")  # 起草、提建议、等人批准，最后到 finish
    graph.add_edge("finish", END)
    return graph.compile(checkpointer=checkpointer)
