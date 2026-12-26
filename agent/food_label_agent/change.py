"""LangGraph 流程 B：配方变更，见 docs/06-change-and-memory-design.md 第 3 节。

和流程 A 的不同：先算变更前后的差别，再找出没有关联、但提到这个产品的内容；只处理变更造成的问题。
"""

import json
import operator
import re
from typing import Annotated, TypedDict

from langgraph.graph import END, START, StateGraph

from . import change_checks, checks, prompts
from .answers import Allergens, Claims, Mentions, Statements
from .approval import add_approval
from .graph import evidence_step


class BadChangeFile(Exception):
    """变更文件的格式不对。"""


def load_change(path):
    """读变更文件，只检查外层的格式。里面的数值由 server 检查。"""
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))  # -sig：记事本存的文件开头可能有 BOM
    except (OSError, ValueError) as error:  # JSON 格式错误是 ValueError 的一种
        raise BadChangeFile(f"读不了 {path}：{error}") from error
    if not isinstance(data, dict) or set(data) != {"id", "product", "reason", "changes"}:
        raise BadChangeFile("变更文件要有而且只有 id、product、reason、changes 这 4 项")
    if not all(isinstance(data[k], str) and data[k].strip() for k in ("id", "product", "reason")) or not isinstance(data["changes"], dict):
        raise BadChangeFile("id、product、reason 是文字，changes 是一组新数值")
    if not re.fullmatch(r"[a-z0-9-]+", data["id"]):  # 编号会用在运行编号里
        raise BadChangeFile("id 只能用小写字母、数字和 -")
    return data


class State(TypedDict, total=False):
    change: dict       # 变更文件的内容
    submit: bool
    content: dict      # 产品内容；确认提到这个产品的条目也会加进来
    result: dict       # check_change 的返回：变更前、变更后
    candidates: list
    mentioned: list
    to_search: list
    issues: Annotated[list, operator.add]  # 三条分支同时加，接在一起
    company_rules: list  # 人确认过的公司规定，见 approval.py
    fixes: list
    report: dict


def make_report(state):
    """collect 做完以后，随时可以做报告。停下等批准时，页面也要显示。"""
    result = state["result"]
    return {
        "product_id": state["change"]["product"],
        "change": state["change"],
        "changed": result["changed"],
        "mentioned": state["mentioned"],
        "issues": checks.unique(state["issues"]),
        "fixes": state["fixes"],
        "not_checked": result["after"]["rules"]["notChecked"] + [
            "Whether the English and French texts agree: the product review checks this",
            "Mentions that use neither the product name nor its category: code cannot list them",
            "Whether a removed ingredient is still named in the allergen statement",
        ],
    }


def build_change_graph(tools, model, checkpointer=None):

    async def load(state):
        product = state["change"]["product"]
        # 先算变更：数值不合格时 server 会拒绝，后面就不用做了。
        result = await tools.call("check_change", productId=product, change=state["change"]["changes"])
        return {
            "result": result,
            "content": await tools.call("get_product_content", productId=product),
            "candidates": await tools.call("find_mentions", productId=product),
        }

    async def confirm_mentions(state):
        product, issues = state["content"]["product"], []
        found = []
        if state["candidates"]:
            answer = await model.ask(prompts.MENTIONS, {
                "product": product["name"], "category": product["category"],
                "candidates": [{"entry": c["entry"], "texts": c["texts"]} for c in state["candidates"]],
            }, Mentions)
            found = [m.model_dump() for m in answer.mentions]
        content, mentioned, invalid = change_checks.merge_mentions(state["content"], state["candidates"], found)
        # 原话对不上的提及不采用，但在报告里说明。
        issues = [change_checks.caused(checks.issue("MENTION", m["entry"], None, m["locale"], "needs_human",
                  f"The model says \"{m['words']}\" refers to the product here, but the text does not contain it"), change_checks.CHANGE) for m in invalid]
        return {"content": content, "mentioned": mentioned, "issues": issues}

    def about(state):
        product = state["content"]["product"]
        return {"product": product["name"], "category": product["category"], "texts": checks.texts(state["content"])}

    # ---- 分支 1：标志和宣传语 ----

    async def find_claims(state):
        answer = await model.ask(prompts.CHANGE_CLAIMS, about(state), Claims)
        claims, invalid = checks.valid_claims(state["content"], [c.model_dump() for c in answer.claims])
        issues, to_search = change_checks.check_claims(state["result"], claims)
        issues += change_checks.check_symbol(state["result"])
        issues += [change_checks.caused(checks.issue("CLAIM", c["entry"], c["field"], c["locale"], "needs_human",
                   f"The model reported \"{c['phrase']}\", but the text does not contain it"), change_checks.CHANGE) for c in invalid]
        return {"issues": issues, "to_search": to_search}

    def after_claims(state):
        return "find_evidence" if state["to_search"] else "claims_done"

    async def find_evidence(state):
        item, rest = state["to_search"][0], state["to_search"][1:]
        item, citations = await evidence_step(tools, model, item)
        if citations is None:
            return {"to_search": [item] + rest}
        why = "the formula changed and code has no rule for this claim. Compare it with the official text" if citations else "the formula changed and no official source was found"
        return {"to_search": rest, "issues": [change_checks.caused(
            checks.issue("CLAIM", *place, "needs_human", f"\"{item['phrase']}\": {why}", item["phrase"], citations), change_checks.CHANGE)
            for place in item["places"]]}

    # ---- 分支 2：过敏原 ----

    async def find_allergens(state):
        old, new = (state["result"][side]["product"]["ingredients"] for side in ("before", "after"))
        if old == new:
            return {}
        answer = await model.ask(prompts.ALLERGENS, {"ingredients": new}, Allergens)
        listed = " ".join(new.values()).lower()
        ingredients = [i.model_dump() for i in answer.ingredients if i.ingredient.strip() and i.ingredient.lower() in listed]
        return {"issues": change_checks.check_allergens(state["result"], ingredients)}

    # ---- 分支 3：过时的说法 ----

    async def find_statements(state):
        old, new = (state["result"][side]["product"]["ingredients"] for side in ("before", "after"))
        data = about(state) | {"changed_nutrients": list(change_checks.values(state["result"]))}
        if old != new:
            data |= {"ingredients_before": old, "ingredients_after": new}
        answer = await model.ask(prompts.STATEMENTS, data, Statements)
        return {"issues": change_checks.check_statements(state["content"], state["result"], [s.model_dump() for s in answer.statements])}

    # ---- 汇合 ----

    async def collect(state):
        return {"fixes": change_checks.to_fix(state["content"], state["change"], checks.unique(state["issues"]))}

    async def finish(state):
        return {"report": make_report(state)}

    graph = StateGraph(State)
    for node in (load, confirm_mentions, find_claims, find_evidence, find_allergens, find_statements, collect, finish):
        graph.add_node(node.__name__, node)
    graph.add_node("claims_done", lambda state: {})

    graph.add_edge(START, "load")
    graph.add_edge("load", "confirm_mentions")
    for branch in ("find_claims", "find_allergens", "find_statements"):
        graph.add_edge("confirm_mentions", branch)
    graph.add_conditional_edges("find_claims", after_claims, ["find_evidence", "claims_done"])
    graph.add_conditional_edges("find_evidence", after_claims, ["find_evidence", "claims_done"])
    graph.add_edge(["claims_done", "find_allergens", "find_statements"], "collect")
    add_approval(graph, tools, model, after="collect")
    graph.add_edge("finish", END)
    return graph.compile(checkpointer=checkpointer)
