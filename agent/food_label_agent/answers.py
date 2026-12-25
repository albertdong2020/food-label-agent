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
