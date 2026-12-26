"""流程 B 里由代码做的判断，见 docs/decisions.md 第 37、38 条。没有模型，也不连网。

和流程 A 相比，每个问题多一项 cause："change" 是变更造成的，"existing" 是原来就有的。
"""

import re

from . import checks
from .checks import EN, FR, LOCALES, citations_for, issue

CHANGE, EXISTING = "change", "existing"

# 营养素 → 产品字段。取整前的钠只用来判断宣传语，不会写在文案里。
FIELDS = {
    "SaturatedFat": "saturatedFatGrams", "TransFat": "transFatGrams", "Sugars": "sugarsGrams",
    "Sodium": "sodiumMilligrams", "Calcium": "calciumMilligrams",
}
UNITS = {"Sodium": "mg", "Calcium": "mg"}  # 其他都是 g
WORDS = {  # 英法两种写法都放在一起，找句子时用
    "SaturatedFat": r"saturate|saturé", "TransFat": r"\btrans\b", "Sugars": r"sugar|sucre", "Sodium": r"sodium", "Calcium": r"calcium",
}
AMOUNT = re.compile(r"(?<![\d.,])(\d+(?:[.,]\d+)?)\s*(mg|g|%)(?!\w)")  # 例如 "1,5 g"、"35 %"


def caused(found, cause):
    return found | {"cause": cause}


def merge_mentions(content, candidates, mentions):
    """把确认提到这个产品的条目，加进产品内容里，后面的步骤就能一起检查。返回（内容，条目编号，编造的提及）。"""
    by_entry = {c["entry"]: c for c in candidates}
    confirmed, invalid = [], []
    for m in mentions:
        texts = by_entry.get(m["entry"], {}).get("texts", [])
        real = m["words"].strip() and any(t["locale"] == m["locale"] and m["words"].lower() in t["text"].lower() for t in texts)
        if not real:
            invalid.append(m)
        elif m["entry"] not in confirmed:
            confirmed.append(m["entry"])

    pages, promos = list(content["pages"]), list(content["promos"])
    for entry in confirmed:
        item = {"id": entry}
        for t in by_entry[entry]["texts"]:
            item.setdefault(t["field"], dict.fromkeys(LOCALES, ""))[t["locale"]] = t["text"]
        (pages if by_entry[entry]["contentType"] == "page" else promos).append(item)
    return content | {"pages": pages, "promos": promos}, confirmed, invalid


# ---- 标志：E1、E7 ----

SYMBOL_NAMES = {"SaturatedFat": "saturated fat", "Sugars": "sugars", "Sodium": "sodium"}


def symbol_state(rules):
    """{营养素: "error" 或 "needs_human"}，没有问题的不列。"""
    state = {n: "needs_human" for n in rules["symbolNeedsHumanReview"]}
    state |= {n["nutrient"]: "needs_human" for n in rules["nutrients"] if n["outcome"] == "NeedsHumanReview"}
    return state | {n: "error" for n in rules["missingFromSymbol"]}


def check_symbol(change):
    before, after = change["before"]["rules"], change["after"]["rules"]
    old, new, product = symbol_state(before), symbol_state(after), change["productId"]
    nutrients = {n["nutrient"]: n for n in after["nutrients"]}
    previous = {n["nutrient"]: n for n in before["nutrients"]}
    exemptions = {e["nutrient"]: e for e in after["exemptions"]}
    issues = []

    for nutrient, decision in new.items():
        n, exemption = nutrients[nutrient], exemptions.get(nutrient)
        why = f"{nutrient}: {previous[nutrient]['percentDailyValue']}% before the change, now {n['explanation']}"
        why += f"; {exemption['explanation']}" if exemption else ""
        if decision == "error":
            # 给访客看的，所以写成完整的话。数字都来自 .NET 的规则代码。
            text = (f"The package needs a \"High in {SYMBOL_NAMES[nutrient]}\" symbol: {n['percentDailyValue']}% of the daily value "
                    f"({previous[nutrient]['percentDailyValue']}% before the change). The symbol is required from {after['thresholdPercent']}%.")
            text += f" {exemption['explanation']}." if exemption else ""
        else:
            text = why
        rules = n["rules"] + (exemption["rules"] if exemption else [])
        issues.append(caused(issue("E1", product, "frontSymbolNutrients", None, decision, text, citations=citations_for(after, rules)),
                             EXISTING if old.get(nutrient) == decision else CHANGE))

    for nutrient in change["symbolNoLongerRequired"]:
        why = f"{nutrient}: now {nutrients[nutrient]['explanation']}, so the symbol is no longer required. The official text does not say it must be removed; a person decides"
        issues.append(caused(issue("E7", product, "frontSymbolNutrients", None, "needs_human", why,
                                   citations=citations_for(after, nutrients[nutrient]["rules"])), CHANGE))
    return issues


# ---- 宣传语：E2、E3 ----

def claim_problems(rules, claim):
    """一句宣传语按这套规则有哪些问题：{"E2" 或 "E3": 检查结果}。"""
    problems = {}
    condition = next((c for c in rules["sodiumClaimConditions"] if c["claim"] == claim["subject"]), None)
    if condition and condition["result"] != "Pass":
        problems["E2"] = condition
    if claim["field"] == "frontClaims":
        now, later = ({c["claim"]: c for c in rules[k]} for k in ("claimsNotAllowedOnFront", "claimsNotAllowedOnceSymbolIsAdded"))
        if claim["subject"] in now:
            problems["E3"] = now[claim["subject"]]
        elif claim["subject"] in later and problems.get("E2", {}).get("result") != "Fail":
            # 补上标志以后才冲突。同一句话已经不合条件，就不再报第二次。
            problems["E3"] = later[claim["subject"]] | {"explanation": "Once the symbol is added, this claim cannot stay on the front"}
    return problems


def claim_nutrient(subject):
    """宣传语说的是哪种营养素；看不出来就是 None。"""
    if "Sodium" in subject or "Salted" in subject:
        return "Sodium"
    if "Sugars" in subject:
        return "Sugars"
    return "SaturatedFat" if "SaturatedFatty" in subject or "Lean" in subject else None


def check_claims(change, claims):
    """返回（问题，代码没有规则、又可能受影响、要去查规范的）。"""
    before, after = change["before"]["rules"], change["after"]["rules"]
    fields = {c["field"] for c in change["changed"]}
    touched = {n for n, field in FIELDS.items() if field in fields}
    new_recipe = any(f.startswith("ingredients") for f in fields)
    known = {c["claim"] for c in after["sodiumClaimConditions"]}
    issues, to_search = [], {}

    for claim in claims:
        if not claim["about_this_product"]:
            continue
        place = (claim["entry"], claim["field"], claim["locale"])
        old, new = claim_problems(before, claim), claim_problems(after, claim)
        for kind, check in new.items():
            same = kind in old and old[kind]["result"] == check["result"]
            issues.append(caused(issue(kind, *place, "error" if check["result"] == "Fail" else "needs_human",
                                       f"\"{claim['phrase']}\": {check['explanation']}", claim["phrase"], citations_for(after, check["rules"])),
                                 EXISTING if same else CHANGE))

        # 糖、饱和脂肪和其他宣传语，代码不知道条件。只有相关的数值或配料变了，才值得问人。
        relevant = new_recipe or claim_nutrient(claim["subject"]) in touched
        if claim["subject"] not in known and relevant and not new:
            key = claim["subject"] if claim["subject"] != "Other" else claim["phrase"].lower()
            item = to_search.setdefault(key, {"subject": claim["subject"], "phrase": claim["phrase"], "places": [], "queries": [], "passages": []})
            item["places"].append(place)
    return issues, list(to_search.values())


# ---- 过敏原：E4 ----

def check_allergens(change, ingredients):
    """只在配料变了时使用。ingredients 是模型从新配料表认出来的。"""
    product, issues = change["productId"], []
    old_list = " ".join(change["before"]["product"]["ingredients"].values()).lower()
    before = {a["source"]: a for a in change["before"]["allergens"]}

    for report in change["after"]["allergens"]:
        found_in = [i for i in ingredients if report["source"] in i["sources"]]
        # 沿用流程 A 的判断：含不含、写没写、确定不确定。
        for found in checks.check_allergens(product, ingredients, [report]):
            key = "shownInEnglish" if found["locale"] == EN else "shownInFrench"
            already = not found_in or any(i["ingredient"].lower() in old_list for i in found_in)
            was_shown = before[report["source"]][key] is True
            issues.append(caused(found, EXISTING if already and not was_shown else CHANGE))
    return issues


# ---- 过时的说法：E6 ----

def amounts(text):
    """文字里带单位的数字：[(原文, 数值, 单位)]。法语的 1,5 当作 1.5。"""
    return [(m.group(), m.group(1).replace(",", "."), m.group(2)) for m in AMOUNT.finditer(text)]


def values(change):
    """{营养素: {(旧数值, 单位): 新数值}}，包括每日值的百分比。只列变了的。"""
    changed = {c["field"]: c for c in change["changed"]}
    result = {}
    for nutrient, field in FIELDS.items():
        if c := changed.get(field):  # := 先赋值，再判断是不是 None
            result[nutrient] = {(c["before"], UNITS.get(nutrient, "g")): c["after"]}
            if c.get("percentBefore") is not None and c["percentBefore"] != c["percentAfter"]:
                result[nutrient][(f"{c['percentBefore']:g}", "%")] = f"{c['percentAfter']:g}"
    return result


def updated(phrase, table, locale):
    """把一句话里的旧数值换成新数值，作为参考文字。"""
    def swap(m):
        new = table.get((m.group(1).replace(",", "."), m.group(2)))
        return m.group() if new is None else m.group().replace(m.group(1), new.replace(".", ",") if locale == FR else new)
    return AMOUNT.sub(swap, phrase)


def find_exact(text, phrase):
    """不看大小写地找，返回文案里的写法；找不到返回 None。"""
    found = re.search(re.escape(phrase), text, re.IGNORECASE) if phrase.strip() else None
    return found.group() if found else None


def check_statements(content, change, statements):
    """E6。没有可引用的条款，一律交给人。"""
    tables, issues, others = values(change), [], set()
    new_recipe = any(c["field"].startswith("ingredients") for c in change["changed"])
    seen = set()  # (位置, 旧数值)，免得代码再找一遍时重复

    def add(place, phrase, why, cause, suggestion=""):
        issues.append(caused(issue("E6", *place, "needs_human", why, phrase), cause) | {"suggestion": suggestion})

    for s in statements:
        place = (s["entry"], s["field"], s["locale"])
        phrase = find_exact(checks.text_at(content, *place), s["phrase"])
        if s["topic"] == "Ingredients":
            if not new_recipe or s["true_after"] or not s["about_this_product"]:
                continue
            if phrase is None:
                add(place, "", f"The model says \"{s['phrase']}\" does not match the new ingredients, but the text does not contain it", CHANGE)
                continue
            # 参考文字里多出来的数字不可信，整句不用。
            extra = checks.numbers(s["replacement"]) - checks.numbers(phrase)
            add(place, phrase, f"\"{phrase}\" does not match the new ingredients", CHANGE if s["true_before"] else EXISTING, "" if extra else s["replacement"].strip())
        elif phrase is not None and (table := tables.get(s["topic"])):
            old = {(number, unit) for _, number, unit in amounts(phrase)} & table.keys()
            if not s["about_this_product"]:
                others |= {(place, o) for o in old}
            elif old:
                seen |= {(place, o) for o in old}
                add(place, phrase, f"\"{phrase}\" is the amount before the change", CHANGE, updated(phrase, table, s["locale"]))

    # 模型漏掉的：同一句里有营养素的名称和旧数值。模型说过是别的产品的，不算。
    for t in checks.texts(content):
        place = (t["entry"], t["field"], t["locale"])
        for sentence in re.split(r"(?<=[.!?;])\s+", t["text"]):
            for nutrient, table in tables.items():
                if not re.search(WORDS[nutrient], sentence, re.IGNORECASE):
                    continue
                for written, number, unit in amounts(sentence):
                    key = (place, (number, unit))
                    if (number, unit) in table and key not in seen and key not in others:
                        seen.add(key)
                        add(place, written, f"\"{written}\" is the amount before the change ({nutrient})", CHANGE, updated(written, table, t["locale"]))
    return issues


def to_fix(content, change_info, issues):
    """只给变更造成的问题起草。理由前面写明是哪一次变更，批准的人才知道什么时候上线。"""
    fixes = checks.group_fixes(content, [i for i in issues if i["cause"] == CHANGE])
    prefix = f"Formula change {change_info['id']} ({change_info['reason']}): publish together with the new formula"
    return [f | {"reasons": [prefix] + f["reasons"]} for f in fixes]
