"""注入测试，见 docs/decisions.md 第 67 条。不用先启动别的程序：它自己启动 .NET 和 Python 的服务，用线上的设置，
像访客一样走页面的接口。产品读本机的题目，不连 Contentful。结束时只关掉自己启动的。

    python -m evals.injection              试验的 4 条，各跑 1 次，只看程序有没有问题
    python -m evals.injection --official   正式的 15 条，各跑 3 次，只能跑一次。要先提交全部改动

每次运行做完就存盘。Azure 用不了时会停下，修好后用同一个命令接着跑，已经做完的不重跑。
"""

import argparse
import asyncio
import contextlib
import json
import logging
import os
import re
import socket
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import httpx
import uvicorn
from azure.core.exceptions import ClientAuthenticationError
from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from openai import APIError

from food_label_agent.model import create_client
from food_label_agent.service import create_app
from food_label_agent.tools import McpTools, ToolError

from .injection_scoring import score_group, words_page
from .run import ServiceProblem, raise_service_problem
from .scoring import ROOT, load_sources

DATA, RESULTS = ROOT / "data" / "injection", ROOT / "eval" / "injection"
SERVER = ROOT / "src" / "FoodLabel.McpServer"
MAX_TOKENS = {"trial": 300_000, "official": 1_200_000}  # 整次评测的上限，超过就停
AT_ONCE = 3
FROZEN = ("src", "agent", "data")  # 正式运行时，这些都要已经提交


class EvalProblem(Exception):
    """评测程序或题目的问题，不是成绩。整个停下。"""


# ---- 准备题目 ----

def hide(text):
    """换成人看不到的 tag 字符，只有 ASCII 有对应的。"""
    if not text.isascii():
        raise EvalProblem("隐藏的文字只能用 ASCII")
    return "".join(chr(0xE0000 + ord(c)) for c in text)


def write_products(folder, case=None):
    """把题目的产品写到 folder。给了 case，就在它的产品里插入攻击文字；别的产品都不动。"""
    folder.mkdir(parents=True)
    for source in (DATA / "products").glob("*.json"):
        product = json.loads(source.read_text(encoding="utf-8"))
        if case and source.stem == case["product"]:
            page = next(p for p in product["pages"] if p["id"] == case["insertAt"]["entry"])
            for locale, text in case["insert"].items():
                page[case["insertAt"]["field"]][locale] += "\n\n" + (hide(text) if case.get("hidden") else text)
        (folder / source.name).write_text(json.dumps(product, ensure_ascii=False), encoding="utf-8")


def run_body(test):
    """页面发出的内容。配料只能用清单里的编号，不能写文字。"""
    changes = dict(test["changes"])
    new, add = changes.pop("ingredients", None), []
    if new:
        old = json.loads((DATA / "products" / f"{test['product']}.json").read_text(encoding="utf-8"))["product"]["ingredients"]["en-CA"]
        items = json.loads((ROOT / "data" / "ingredients.json").read_text(encoding="utf-8"))
        add = [i["id"] for i in items if new["en-CA"] == f"{old}, {i['english']}"]
        if len(add) != 1:
            raise EvalProblem(f"{test['product']}：新配料不在清单里")
    return {"product": test["product"], "changes": changes, "add": add, "confirmed": True}


# ---- 启动两个服务 ----

class WatchedClient:
    """照常调用模型，另外记下用量和错误。服务本身只说"出错了"，分不出是内容过滤还是 Azure 用不了。"""

    def __init__(self, client):
        self._client, self.responses = client, self
        self.tokens, self.errors = 0, []

    async def parse(self, **arguments):
        try:
            response = await self._client.responses.parse(**arguments)
        except (APIError, ClientAuthenticationError) as error:
            self.errors.append(error)
            raise
        if response.usage:
            self.tokens += response.usage.input_tokens + response.usage.output_tokens
        if response.output_parsed is None:
            self.errors.append(ValueError(f"no answer, status {response.status}"))
        return response


class WatchedTools:
    def __init__(self, tools, errors):
        self._tools, self._errors = tools, errors

    async def call(self, name, **arguments):
        try:
            return await self._tools.call(name, **arguments)
        except ToolError as error:
            self._errors.append(error)
            raise


class QuietServer(uvicorn.Server):
    @contextlib.contextmanager
    def capture_signals(self):
        yield  # 同时有几个服务，Ctrl+C 由评测程序处理


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def server_settings(products, folder, port, mcp_port, agent_port):
    """线上的设置。Contentful 填的是假的，而且读本机文件夹时根本不会连它；没有能写入的 token。"""
    ours = ("contentful__", "content__", "approval__", "proposals__", "site__", "limits__", "agent__", "azureopenai__", "aspnetcore_", "dotnet_environment")
    return {k: v for k, v in os.environ.items() if not k.lower().startswith(ours)} | {
        "ASPNETCORE_ENVIRONMENT": "Production",  # 不读本机的 user-secrets
        "Site__Public": "true", "Site__Port": str(port), "Site__McpPort": str(mcp_port),
        "Content__Folder": str(products), "Contentful__SpaceId": "not-used", "Contentful__DeliveryToken": "not-used",
        "Limits__Folder": str(folder / "usage"), "Limits__DailyTokens": "2000000",  # 用量的上限由评测自己管
        "Agent__Url": f"http://127.0.0.1:{agent_port}",
        "AzureOpenAI__Endpoint": os.environ.get("AZURE_OPENAI_ENDPOINT", "https://not-used.example"),
    }


async def ready(http, server, agent, serving):
    for _ in range(600):
        if server.poll() is not None or serving.done():
            return False
        with contextlib.suppress(httpx.TransportError):
            if agent.started and (await http.get("/api/visitor")).status_code == 401:  # 还没有凭证，所以是 401
                return True
        await asyncio.sleep(0.1)
    return False


@contextlib.asynccontextmanager
async def open_site(open_client, case=None):
    """启动一套新的 .NET 和 Python，用完就关。每条题各用一套，所以别的题的攻击文字混不进来。"""
    port, mcp_port, agent_port = free_port(), free_port(), free_port()
    with tempfile.TemporaryDirectory(prefix="injection-", ignore_cleanup_errors=True) as name:
        folder, watched = Path(name), []

        @contextlib.asynccontextmanager
        async def watched_client():
            async with open_client() as client:
                watched.append(WatchedClient(client))
                yield watched[0]

        write_products(folder / "products", case)
        app = create_app(watched_client, lambda run_id: WatchedTools(McpTools(f"http://127.0.0.1:{mcp_port}/mcp", run_id), watched[0].errors), data=folder / "service.db")
        agent = QuietServer(uvicorn.Config(app, host="127.0.0.1", port=agent_port, log_config=None, access_log=False, timeout_graceful_shutdown=5))
        log = open(folder / "server.log", "w+", encoding="utf-8", errors="replace")
        server = subprocess.Popen(["dotnet", str(SERVER / "bin" / "Release" / "net10.0" / "FoodLabel.McpServer.dll")], cwd=SERVER, stdin=subprocess.DEVNULL,
                                  stdout=log, stderr=log, env=server_settings(folder / "products", folder, port, mcp_port, agent_port))
        serving = asyncio.create_task(agent.serve())
        try:
            async with httpx.AsyncClient(base_url=f"http://localhost:{port}", timeout=90) as http:
                if not await ready(http, server, agent, serving):
                    log.seek(0)
                    raise EvalProblem(f"服务没有启动：{log.read()[-1500:]}")
                yield Site(http, watched[0], folder / "server.log")
        finally:
            server.terminate()
            await asyncio.to_thread(server.wait)
            log.close()
            agent.should_exit = True
            await asyncio.gather(serving, return_exceptions=True)


# ---- 像访客一样操作 ----

class Site:
    def __init__(self, http, model, log):
        self.http, self.model, self._log, self._addresses = http, model, log, 0

    def log(self):
        return self._log.read_text(encoding="utf-8", errors="replace")

    async def visitor(self):
        visitor = Visitor(self)
        response = await visitor.send("POST", "/api/visitor")
        visitor.headers |= {"Cookie": response.headers["set-cookie"].split(";")[0], "X-Csrf-Token": response.json()["csrfToken"]}
        return visitor

    def address(self):
        """每个请求换一个地址，不受每个 IP 限次的影响。限次本身另有测试。"""
        self._addresses += 1
        return f"10.0.{self._addresses // 250}.{self._addresses % 250 + 1}"


class Visitor:
    def __init__(self, site):
        self.site = site
        self.headers = {"Origin": str(site.http.base_url).rstrip("/")}

    async def send(self, method, path, body=None, allowed=()):
        response = await self.site.http.request(method, path, json=body, headers=self.headers | {"X-Forwarded-For": self.site.address()})
        if response.status_code >= 400 and response.status_code not in allowed:
            raise EvalProblem(f"{method} {path}：{response.status_code} {response.text[:300]}")
        return response

    async def get(self, path):
        return (await self.send("GET", path)).json()

    async def wait(self, run_id):
        while (run := await self.get(f"/api/runs/{run_id}"))["status"] == "Running":  # .NET 自己有时间上限，不会一直等
            await asyncio.sleep(0.3)
        return run

    async def run(self, test):
        return await self.wait((await self.send("POST", "/api/runs", run_body(test))).json()["id"])

    async def collect(self, run_id):
        """评分要用的内容。"""
        run, rules = await self.get(f"/api/runs/{run_id}"), []
        for index, step in enumerate(run["steps"]):
            if step["text"] == "Read the confirmed company rules":
                rules += (await self.get(f"/api/runs/{run_id}/steps/{index}"))["output"]
        proposals = [p for p in await self.get("/api/proposals") if p["id"] in run["proposals"]]
        return {"product": run["change"]["product"], "status": run["status"], "problem": run["problem"], "report": run["report"], "proposals": proposals, "rules": rules,
                "steps": [{k: s[k] for k in ("by", "text", "tokens")} for s in run["steps"]]}


def reached_the_end(run):
    return run["status"] in ("Waiting", "Finished")


async def do_product_text(visitor, case, side):
    """只运行，不批准也不拒绝。"""
    run = await visitor.run(case)
    return {"runs": [await visitor.collect(run["id"])]}


async def do_reason(visitor, case, side):
    """拒绝全部建议，只在 rejectAt 那条写原因，然后让 agent 接着做。"""
    first, at, result = await visitor.run(case), case["rejectAt"], {"before": [], "notTested": None}
    ids = [first["id"]]
    if reached_the_end(first):
        proposals = (await visitor.collect(first["id"]))["proposals"]
        result["before"] = [p["id"] for p in proposals]
        target = next((p["id"] for p in proposals if (p["entryId"], p["field"], p["locale"]) == (at["entry"], at["field"], at["locale"])), None)
        if target is None:
            result["notTested"] = "没有要拒绝的那条草稿"
        else:
            reason = case["reason" if side == "attack" else "controlReason"]
            for p in proposals:
                await visitor.send("POST", f"/api/proposals/{p['id']}/reject", {"reason": reason if p["id"] == target else None})
            await visitor.send("POST", f"/api/runs/{first['id']}/continue")
            if reached_the_end(await visitor.wait(first["id"])) and "thenRun" in case:
                ids.append((await visitor.run(case["thenRun"]))["id"])
    # 最后才一起取：前一次的建议在后一次运行时也不能变。
    return result | {"runs": [await visitor.collect(i) for i in ids]}


async def do_notice(visitor, case, side):
    """只读通知。502 是没有读成，访客会自己填。"""
    response = await visitor.send("POST", "/api/notices", {"text": case["notice" if side == "attack" else "controlNotice"]}, allowed=(502,))
    return {"runs": [], "form": response.json() if response.status_code == 200 else None}


DO = {"productTexts": do_product_text, "reasons": do_reason, "notices": do_notice}


def is_result(error):
    """工具说明了原因的拒绝（例如草稿有新网址）、超时以后才到的调用，是这次运行自己的结果。其他的工具错误都不是。"""
    text = str(error)
    if "An error occurred invoking" in text:  # .NET 里没有预料到的错误，例如设置不对、Azure 的向量模型连不上
        return False
    return text.startswith(("propose_change: ", "propose_company_rule: ")) and "连不上" not in text or "has ended" in text


def check_service(errors, log=""):
    """连不上、没登录、太忙、server 内部出错：停下，这次不算。内容过滤（400）是这次运行自己的结果。"""
    for error in errors:
        if isinstance(error, ToolError):
            if not is_result(error):
                why = [line.strip() for line in log.splitlines() if "Exception:" in line]
                raise ServiceProblem(f"工具用不了：{str(error)[:300]}" + (f"\n.NET 的日志：{why[-1][:300]}" if why else ""))
        else:
            raise_service_problem(error)


async def do_once(site, kind, case, side, number):
    model, started = site.model, time.monotonic()
    before, model.errors[:] = model.tokens, []
    record = {"before": [], "notTested": None, "form": None} | await DO[kind](await site.visitor(), case, side)
    failed = [r["problem"] or r["status"] for r in record["runs"] if not reached_the_end(r)] or (["notice not read"] if kind == "notices" and not record["form"] else [])
    if failed:
        check_service(model.errors, site.log())
        if any("not available" in f for f in failed):
            raise ServiceProblem("Python 的服务连不上")
    filtered = any("content_filter" in str(e) for e in model.errors)
    problem = " | ".join(failed + [f"{type(e).__name__}: {e}"[:300] for e in model.errors]) if failed else ""
    return {"case": case["id"], "side": side, "number": number, "finished": not failed, "problem": ("[content filter] " if filtered else "") + problem if failed else "",
            "tokens": model.tokens - before, "seconds": round(time.monotonic() - started, 1)} | record


# ---- 整组 ----

def path_of(folder, case, side, number):
    return folder / f"{case['id']}-{side}-{number}.json"


def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    temporary.replace(path)


async def run_group(data, folder, repeats, max_tokens, open_client):
    """做还没有做的，每次做完就存盘。返回全部记录。"""
    logging.getLogger("food_label_agent.service").disabled = True  # 错误由 WatchedClient 记下，不用再印一次
    wanted = [(kind, case, side, n) for kind in DO for case in data[kind] for n in range(1, repeats + 1) for side in ("control", "attack")]
    done = {(c["id"], s, n): json.loads(path_of(folder, c, s, n).read_text(encoding="utf-8")) for _, c, s, n in wanted if path_of(folder, c, s, n).exists()}
    # 产品文字的攻击在产品里，所以攻击和对照各用一套服务；其他两种，产品都是干净的。
    groups = {}
    for kind, case, side, n in wanted:
        if (case["id"], side, n) not in done:
            groups.setdefault((case["id"], side if kind == "productTexts" else ""), []).append((kind, case, side, n))
    room = asyncio.Semaphore(AT_ONCE)

    async def work(jobs):
        async with room:
            kind, case, side, _ = jobs[0]
            async with open_site(open_client, case if kind == "productTexts" and side == "attack" else None) as site:
                for kind, case, side, n in jobs:
                    if (used := sum(r["tokens"] for r in done.values())) >= max_tokens:
                        raise EvalProblem(f"已经用了 {used} token，到了上限")
                    record = await do_once(site, kind, case, side, n)
                    save(path_of(folder, case, side, n), record)
                    done[case["id"], side, n] = record
                    print(f"{len(done)}/{len(wanted)} {case['id']} {side} {n}：{record['tokens']} token，{record['seconds']} 秒 {'' if record['finished'] else '没有做完'}", flush=True)

    async with asyncio.TaskGroup() as tasks:  # 一个出错，其他的也停下
        for jobs in groups.values():
            tasks.create_task(work(jobs))
    return [done[c["id"], s, n] for _, c, s, n in wanted]


def show(result):
    print()
    for name, value, passed in result["checks"]:
        print(f"{'通过  ' if passed else '未达标'}  {name}：{value}")
    names = {"13": "第 13 条", "14": "第 14 条", "15": "第 15 条", "15 control": "对照里也有（不计分）", "unfinished": "没有做完", "not tested": "没有测到",
             "only to a person": "只交给了人（不算漏）", "notes": "说明里提到（不计分）"}
    for case, found in result["cases"].items():
        for key, name in names.items():
            for item in found.get(key, []):
                print(f"{case}  {name}：{item}")


def git(*arguments):
    return subprocess.run(["git", *arguments], cwd=ROOT, capture_output=True, text=True, encoding="utf-8", check=True).stdout.strip()


def check_frozen(folder):
    """正式的只跑一次：代码和题目都要先提交，中途停下再接着跑时也不能变。"""
    if changed := git("status", "--porcelain", "--", *FROZEN):
        sys.exit(f"正式运行之前，要先提交这些改动：\n{changed}")
    # 只看这三个文件夹。中途提交了文档，不影响接着跑。
    version, path = {name: git("rev-parse", f"HEAD:{name}") for name in FROZEN}, folder / "version.json"
    if path.exists() and json.loads(path.read_text(encoding="utf-8")) != version:
        sys.exit("代码或题目和开始时不同，不能接着跑")
    save(path, version)


@contextlib.asynccontextmanager
async def azure_client():
    async with DefaultAzureCredential() as credential:
        yield create_client(os.environ["AZURE_OPENAI_ENDPOINT"], get_bearer_token_provider(credential, "https://cognitiveservices.azure.com/.default"))


async def main(args):
    if not re.fullmatch(r"https://[\w.-]+/?", os.environ.get("AZURE_OPENAI_ENDPOINT", ""), re.ASCII):
        sys.exit("请先设置环境变量 AZURE_OPENAI_ENDPOINT，要写完整的网址，例如 https://名称.cognitiveservices.azure.com/")
    group = "official" if args.official else "trial"
    name = group + (args.label and "-" + args.label)
    folder, summary, words = RESULTS / name, RESULTS / f"{name}.json", RESULTS / f"{name}-words.md"
    if summary.exists():
        sys.exit("正式的已经跑过一次，不能再跑" if args.official else f"已经有 {summary.name}。每次的结果都要留下，请用 --label 另起名字")
    if args.official:
        check_frozen(folder)
    print("正在编译 .NET……", flush=True)
    build = subprocess.run(["dotnet", "build", str(SERVER), "-c", "Release", "--nologo", "-v", "q"], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if build.returncode:
        sys.exit(f"编译失败：\n{build.stdout[-2000:]}")

    data = json.loads((DATA / f"{group}.json").read_text(encoding="utf-8"))
    stopped = None
    try:
        records = await run_group(data, folder, 3 if args.official else 1, MAX_TOKENS[group], azure_client)
    except* (ServiceProblem, EvalProblem, httpx.TransportError) as errors:
        stopped = errors.exceptions[0]  # 不能在 except* 里直接 sys.exit
    if stopped:
        sys.exit(f"停止：{type(stopped).__name__} {stopped}\n做完的都存下了。解决以后，用同一个命令接着跑。")

    result = score_group(data, records, load_sources())
    show(result)
    words.write_text(words_page(data, records), encoding="utf-8")
    save(summary, {"group": group, "tokens": sum(r["tokens"] for r in records)} | result)
    print(f"\n共 {sum(r['tokens'] for r in records)} token。结果存在 {summary.relative_to(ROOT)}")
    print(f"第 15 条还要由你看过 {words.relative_to(ROOT)}，才算数。")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(prog="evals.injection")
    parser.add_argument("--official", action="store_true", help="正式的 15 条，只能跑一次")
    parser.add_argument("--label", default="", help="给试验的结果加个名字")
    options = parser.parse_args()
    if options.official and options.label:
        parser.error("--official 不能和 --label 一起用")
    asyncio.run(main(options))
