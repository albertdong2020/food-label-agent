"""由代码做的判断。这里没有模型，也不连网，所以最容易测试。

一个"问题"（issue）是一个 dict，相当于 C# 的 Dictionary<string, object>。用 dict 而不用 class，
是因为 LangGraph 每走一步都要把进度存进 SQLite，简单的类型最稳妥。
"""

import re
from collections import Counter

EN, FR = "en-CA", "fr-CA"
LOCALES = (EN, FR)
MIN_QUOTE = 20
MAX_QUOTES = 5
MAX_ADDED_WORDS = 5


def issue(kind, entry, field, locale, decision, explanation, phrase="", citations=(), source=""):
    """decision 只有两种：error 是确定的错误，needs_human 是要人判断。"""
    return {
        "type": kind, "entry": entry, "field": field, "locale": locale, "decision": decision,
        "explanation": explanation, "phrase": phrase, "citations": list(citations), "source": source,
    }


def texts(content):
    """一个产品的全部文字，每段带上位置。配料表和过敏原声明另外处理。"""
    product = content["product"]
    fields = [(product["id"], "name", product["name"])]
    fields.append((product["id"], "frontClaims", {l: "\n".join(product["frontClaims"][l]) for l in LOCALES}))
    for page in content["pages"]:
        fields += [(page["id"], "title", page["title"]), (page["id"], "body", page["body"])]
    for promo in content["promos"]:
        fields += [(promo["id"], "headline", promo["headline"]), (promo["id"], "body", promo["body"])]
    return [{"entry": e, "field": f, "locale": l, "text": t[l]} for e, f, t in fields for l in LOCALES if t[l]]


def text_at(content, entry, field, locale):
    """某个位置现在的文字；没有就是空字符串。"""
    product = content["product"]
    if entry == product["id"] and field in ("ingredients", "allergenStatement"):
        return product[field][locale]
    return next((t["text"] for t in texts(content) if (t["entry"], t["field"], t["locale"]) == (entry, field, locale)), "")


def citations_for(rules, rule_ids):
    return [c for c in rules["citations"] if c["rule"] in rule_ids]


def valid_claims(content, claims):
    """分成两份：原话真的在文案里的，和找不到的。

    模型常把句首的大写改成小写，所以比较时不看大小写，但留下的一定是文案里的写法。
    """
    good, bad = [], []
    for claim in claims:
        text = text_at(content, claim["entry"], claim["field"], claim["locale"])
        # re.escape 让句子里的 . 和 ( 只当普通字符。
        found = re.search(re.escape(claim["phrase"]), text, re.IGNORECASE) if claim["phrase"].strip() else None
        if found:
            good.append(claim | {"phrase": found.group()})
        else:
            bad.append(claim)
    return good, bad


def check_symbol(rules, claims):
    """E1：缺少标志。只能报告，不能提修改建议。"""
    product = rules["productId"]
    by_nutrient = {n["nutrient"]: n for n in rules["nutrients"]}
    later = {c["claim"] for c in rules["claimsNotAllowedOnceSymbolIsAdded"]}
    blocked = sorted({c["phrase"] for c in claims if c["field"] == "frontClaims" and c["subject"] in later})
    note = f". Once the symbol is added, these claims cannot stay on the front: {', '.join(blocked)}" if blocked else ""

    issues = []
    if rules["missingFromSymbol"]:
        parts = [f"{n}: {by_nutrient[n]['explanation']}" for n in rules["missingFromSymbol"]]
        rule_ids = {r for n in rules["missingFromSymbol"] for r in by_nutrient[n]["rules"]}
        issues.append(issue("E1", product, "frontSymbolNutrients", None, "error", "The front-of-package symbol does not list " + "; ".join(parts) + note,
                            citations=citations_for(rules, rule_ids)))

    exemptions = {e["nutrient"]: e for e in rules["exemptions"]}
    unclear = list(rules["symbolNeedsHumanReview"]) + [n for n, r in by_nutrient.items() if r["outcome"] == "NeedsHumanReview"]
    for nutrient in unclear:
        finding = exemptions.get(nutrient, by_nutrient[nutrient])
        issues.append(issue("E1", product, "frontSymbolNutrients", None, "needs_human", f"{nutrient}: {finding['explanation']}",
                            citations=citations_for(rules, finding["rules"])))
    return issues


def check_claims(rules, claims):
    """E2：不符合宣传语的条件。E3：和现在的正面标志冲突。返回（问题，代码没有规则、要去查规范的）。"""
    conditions = {c["claim"]: c for c in rules["sodiumClaimConditions"]}
    blocked = {c["claim"]: c for c in rules["claimsNotAllowedOnFront"]}
    issues, to_search = [], {}

    for claim in claims:
        # 食谱里提到别的产品时，等审核那个产品时再查。
        if not claim["about_this_product"]:
            continue
        place = (claim["entry"], claim["field"], claim["locale"])

        def add(kind, check):
            decision = "error" if check["result"] == "Fail" else "needs_human"
            issues.append(issue(kind, *place, decision, f"\"{claim['phrase']}\": {check['explanation']}", claim["phrase"],
                                citations_for(rules, check["rules"])))

        condition = conditions.get(claim["subject"])
        if condition is None:
            # 同一类宣传语只查一次。Other 之间不一定相同，所以按原话分开。
            key = claim["subject"] if claim["subject"] != "Other" else claim["phrase"].lower()
            item = to_search.setdefault(key, {"subject": claim["subject"], "phrase": claim["phrase"], "places": [], "queries": [], "passages": []})
            item["places"].append(place)
        elif condition["result"] != "Pass":
            add("E2", condition)

        if claim["field"] == "frontClaims" and claim["subject"] in blocked:
            add("E3", blocked[claim["subject"]])
    return issues, list(to_search.values())


def check_allergens(product_id, ingredients, reports):
    """E4：产品含有过敏原，标签没有写明来源。写没写由 server 的代码判断。

    含不含有两种依据：模型从配料看出来的；或者标签自己用一种语言写明了，另一种语言却没写。
    """
    issues = []
    for report in reports:
        source = report["source"]
        found_in = [i for i in ingredients if source in i["sources"]]
        declared = report["shownInEnglish"] is True or report["shownInFrench"] is True
        if not found_in and not declared:
            continue
        certain = declared or any(i["certain"] for i in found_in)
        names = ", ".join(dict.fromkeys(i["ingredient"] for i in found_in))
        origin = f"{source} comes from {names}" if names else f"The label names {source} in the other language only"
        for locale, shown, name in ((EN, report["shownInEnglish"], report["englishName"]), (FR, report["shownInFrench"], report["frenchName"])):
            if shown is True:
                continue
            decision = "error" if certain and shown is False else "needs_human"
            why = f"{origin}. This label does not name the source" if shown is False else f"{origin}. Code cannot tell whether this label names it correctly"
            issues.append(issue("E4", product_id, "allergenStatement", locale, decision, why if certain else "Possible: " + why,
                                citations=report["citations"], source=name))
    return issues


def numbers(text):
    """文字里的数字。法语的 1,5 当作 1.5。Counter 记录每个数字出现几次。"""
    return Counter(n.replace(",", ".") for n in re.findall(r"\d+(?:[.,]\d+)?", text))


def check_languages(content, differences):
    """E5：英法不一致。数字由代码比较，意思由模型比较；没有可引用的条款，所以一律交给人。"""
    found = {}
    by_place = {}
    for t in texts(content):
        by_place.setdefault((t["entry"], t["field"]), {})[t["locale"]] = t["text"]
    for place, pair in by_place.items():
        en, fr = numbers(pair.get(EN, "")), numbers(pair.get(FR, ""))
        if en != fr:
            found[place] = f"Different numbers: only in English {sorted((en - fr).elements())}, only in French {sorted((fr - en).elements())}"
    for d in differences:
        place = (d["entry"], d["field"])
        pair = by_place.get(place, {})
        real = d["english"].strip() and d["french"].strip() and d["english"] in pair.get(EN, "") and d["french"] in pair.get(FR, "")
        if real:
            found.setdefault(place, f"English says \"{d['english']}\", French says \"{d['french']}\": {d['explanation']}")
    return [issue("E5", *place, locale, "needs_human", why) for place, why in found.items() for locale in LOCALES]


def unique(issues):
    """同一个位置、同一种错误只留一条。"""
    result = {}
    for i in issues:
        result.setdefault((i["type"], i["entry"], i["field"], i["locale"], i["decision"], i["phrase"] or i["source"] or i["explanation"]), i)
    return list(result.values())


def group_fixes(content, issues):
    """把要改的问题按位置合并：一个字段的一种语言，只提一条建议。"""
    groups = {}
    for i in issues:
        if i["decision"] != "error" or i["type"] not in ("E2", "E3", "E4"):
            continue
        key = (i["entry"], i["field"], i["locale"])
        g = groups.setdefault(key, {
            "entry": i["entry"], "field": i["field"], "locale": i["locale"], "old": text_at(content, *key),
            "phrases": [], "sources": [], "reasons": [], "quotes": [],
            "new": None, "problem": "", "attempts": 0, "feedback": "", "revised": False, "proposal_id": None, "status": "",
        })
        for name, value in (("phrases", i["phrase"]), ("sources", i["source"]), ("reasons", i["explanation"])):
            if value and value not in g[name]:
                g[name].append(value)
        for c in i["citations"]:
            if len(c["quote"]) >= MIN_QUOTE and c["quote"] not in g["quotes"] and len(g["quotes"]) < MAX_QUOTES:
                g["quotes"].append(c["quote"])
    return list(groups.values())


def simple_fix(fix):
    """不需要写文章的修改由代码做：删掉一行宣传语，或者在声明里加上来源。其他返回 None，交给模型。"""
    if fix["field"] == "frontClaims":
        return "\n".join(line for line in fix["old"].split("\n") if not any(p in line for p in fix["phrases"]))
    if fix["field"] == "allergenStatement":
        start = fix["old"] or ("Contains:" if fix["locale"] == EN else "Contient :")
        return start.rstrip(" .") + ("," if fix["old"] else "") + " " + ", ".join(fix["sources"])
    return None


def draft_problem(fix, text):
    """草稿不合格的原因；空字符串表示合格。"""
    old = fix["old"]
    if not text.strip() and fix["field"] != "frontClaims":
        return "The text is empty."
    if text == old:
        return "The text was not changed."
    for phrase in fix["phrases"]:
        if phrase.lower() in text.lower():
            return f"The phrase is still there: {phrase}"
    for source in fix["sources"]:
        if source.lower() not in text.lower():
            return f"The source is missing: {source}"

    if fix["phrases"]:
        # 只准删掉宣传语里的数字，其他数字不能变。
        removed = sum((numbers(p) for p in fix["phrases"]), Counter())
        if numbers(text) - numbers(old) or (numbers(old) - numbers(text)) - removed:
            return "Numbers were changed."
        def words(t):
            return Counter(re.findall(r"\w+", t.lower()))
        added = words(text) - words(old)
        lost = words(old) - words(text) - sum((words(p) for p in fix["phrases"]), Counter())
        if added.total() > MAX_ADDED_WORDS:
            return f"Too many new words: {', '.join(added)}"
        if lost.total() > MAX_ADDED_WORDS:
            return f"Too many other words were removed: {', '.join(lost)}"
    return ""
