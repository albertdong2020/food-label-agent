"""起草修改、代码检查、提建议、等人批准。流程 A 和流程 B 共用。

state 里要有 fixes（checks.group_fixes 的结果）和 submit，图里要有一个叫 finish 的 node。
"""

from langgraph.types import interrupt

from . import checks, prompts
from .answers import Draft

MAX_DRAFTS = 2  # 第一次，加上重写 1 次
WAITING = ("Pending", "Applying", "Undoing")


def unfinished(fix):
    return fix["new"] is None and fix["attempts"] < MAX_DRAFTS


def add_approval(graph, tools, model, after):
    """把这几步加进图里，接在 after 这个 node 后面。"""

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

    for node in (write_drafts, propose, wait_for_person, read_decisions):
        graph.add_node(node.__name__, node)
    graph.add_edge(after, "write_drafts")
    graph.add_conditional_edges("write_drafts", after_drafts, ["write_drafts", "propose", "finish"])
    graph.add_edge("propose", "wait_for_person")
    graph.add_edge("wait_for_person", "read_decisions")
    graph.add_conditional_edges("read_decisions", after_decisions, ["write_drafts", "wait_for_person", "finish"])
