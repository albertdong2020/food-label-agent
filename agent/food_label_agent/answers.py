"""模型的回答格式。模型只能按这些格式回答，没有"通过审核"或"发布"这种选项。

pydantic 的 BaseModel 相当于 C# 的 record 加上验证：类型不对就报错。
Literal["a", "b"] 相当于只能取这几个值的 enum。
"""

from typing import Literal

from pydantic import BaseModel, Field

Locale = Literal["en-CA", "fr-CA"]

# 和 .NET 的 ClaimSubject 相同；Other 表示官方表里没有的营养说法。
ClaimSubject = Literal[
    "FreeOfSaturatedFattyAcids", "LowInSaturatedFattyAcids", "ReducedInSaturatedFattyAcids", "LowerInSaturatedFattyAcids",
    "FreeOfSodium", "LowInSodium", "ReducedInSodium", "LowerInSodium", "NoAddedSodium", "LightlySalted",
    "FreeOfSugars", "LowInSugars", "ReducedInSugars", "LowerInSugars", "NoAddedSugars",
    "Lean", "ExtraLean", "Other",
]

# 和 .NET 的 AllergenSource 相同。
AllergenSource = Literal[
    "Almonds", "BrazilNuts", "Cashews", "Hazelnuts", "MacadamiaNuts", "Pecans", "PineNuts", "Pistachios", "Walnuts",
    "Peanuts", "Sesame", "Wheat", "Triticale", "Eggs", "Milk", "Soy", "Crustaceans", "Molluscs", "Fish", "Mustard",
    "Barley", "Oats", "Rye",
]


class Claim(BaseModel):
    entry: str
    field: str
    locale: Locale
    phrase: str = Field(description="The claim, copied character for character from the text.")
    subject: ClaimSubject
    about_this_product: bool = Field(description="False if the claim describes another product, for example in a shared recipe.")


class Claims(BaseModel):
    claims: list[Claim]


class Ingredient(BaseModel):
    ingredient: str = Field(description="The ingredient or component, copied from the English or French list.")
    sources: list[AllergenSource]
    certain: bool = Field(description="False if the ingredient may contain the source but the name does not settle it.")


class Allergens(BaseModel):
    ingredients: list[Ingredient]


class Difference(BaseModel):
    entry: str
    field: str
    english: str = Field(description="The conflicting words, copied character for character from the English text.")
    french: str = Field(description="The conflicting words, copied character for character from the French text.")
    explanation: str


class Differences(BaseModel):
    differences: list[Difference]


class EvidenceStep(BaseModel):
    action: Literal["search", "quote", "give_up"]
    query: str = Field(description="Only for search: what to look for. Otherwise empty.")
    language: Literal["en", "fr"]
    quote: str = Field(description="Only for quote: words copied character for character from a passage. Otherwise empty.")
    explanation: str


class Draft(BaseModel):
    text: str = Field(description="The complete new text of the field.")


# ---- 流程 B：配方变更 ----

class Mention(BaseModel):
    entry: str
    locale: Locale
    words: str = Field(description="The words that refer to the product or to a group that includes it, copied character for character from the text.")


class Mentions(BaseModel):
    mentions: list[Mention]


class Statement(BaseModel):
    entry: str
    field: str
    locale: Locale
    phrase: str = Field(description="The shortest part that carries the statement, copied character for character from the text.")
    topic: Literal["SaturatedFat", "TransFat", "Sugars", "Sodium", "Calcium", "Ingredients"]
    about_this_product: bool = Field(description="False if the statement describes another product.")
    true_before: bool = Field(description="Only for Ingredients: was it true with the old ingredient list? Otherwise true.")
    true_after: bool = Field(description="Only for Ingredients: is it true with the new ingredient list? Otherwise true.")
    replacement: str = Field(description="Only for Ingredients that are no longer true: corrected words for a person to consider, without numbers. Otherwise empty.")


class Statements(BaseModel):
    statements: list[Statement]


# ---- 长期记忆：公司自己的写作规定 ----

class StyledText(BaseModel):
    text: str = Field(description="The complete text, adjusted to the company rules.")


class RuleSuggestion(BaseModel):
    is_lasting_rule: bool = Field(description="True only if the person states how texts should be written in general, not just in this one.")
    quote: str = Field(description="The words of the reason that state the rule, copied character for character. Empty if there is no lasting rule.")
    language: Literal["English", "French", "Both"]
    text: str = Field(description="The rule in one short line, in the language the person used. Empty if there is no lasting rule.")


# ---- 读变更通知。字段名称要和 .NET 的 NoticeReading 相同。 ----

class NoticeValue(BaseModel):
    nutrient: Literal["SaturatedFat", "TransFat", "Sugars", "Sodium", "Calcium"]
    old: str = Field(description="The current amount as written, digits only, for example 4,5 or 210. Empty if the notice does not give it.")
    new: str = Field(description="The new amount as written, digits only. Empty if the notice gives only a difference or a percentage.")
    basis: Literal["PerServing", "Per100", "Other", "NotStated"] = Field(description="What the amount refers to. NotStated if the notice does not say it for this amount.")
    stated: str = Field(description="The words that state the basis, copied character for character, for example 'per serving'. Empty if not stated.")
    quote: str = Field(description="The words with the nutrient, both amounts and the units, copied character for character from one line. In a table, the whole row.")


class NoticeIngredient(BaseModel):
    action: Literal["Add", "Remove"]
    name: str = Field(description="Only the name of the ingredient, copied character for character.")
    quote: str = Field(description="The sentence that says it is added or removed, copied character for character.")


class NoticeReading(BaseModel):
    notice: bool = Field(description="True if the text announces a change to the formula or label data of a food product.")
    products: list[str] = Field(description="One item for each product that changes: its fullest name or its code, copied character for character.")
    values: list[NoticeValue]
    ingredients: list[NoticeIngredient]
    others: list[str] = Field(description="Sentences about any other change to the product, copied character for character.")
