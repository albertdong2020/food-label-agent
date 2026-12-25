namespace FoodLabel.Rules;

/// <summary>Table of Permitted Nutrient Content Statements and Claims 里的项目（第 1 栏）。</summary>
public enum ClaimSubject
{
    FreeOfSaturatedFattyAcids,    // 18
    LowInSaturatedFattyAcids,     // 19
    ReducedInSaturatedFattyAcids, // 20
    LowerInSaturatedFattyAcids,   // 21
    FreeOfSodium,                 // 31
    LowInSodium,                  // 32
    ReducedInSodium,              // 33
    LowerInSodium,                // 34
    NoAddedSodium,                // 35
    LightlySalted,                // 36
    FreeOfSugars,                 // 37
    LowInSugars,                  // 37.1
    ReducedInSugars,              // 38
    LowerInSugars,                // 39
    NoAddedSugars,                // 40
    Lean,                         // 46
    ExtraLean                     // 47
}

/// <summary>
/// 判断钠宣传语需要的食品数据。null 表示"不知道"，结果会是"需要人判断"。
/// </summary>
public sealed record SodiumFacts
{
    public Quantity? ServingSize { get; init; }
    public Quantity? ReferenceAmount { get; init; }

    /// <summary>见 <see cref="ProductFacts.ReferenceAmountIsForPreparedFoodOnly"/>。</summary>
    public bool? ReferenceAmountIsForPreparedFoodOnly { get; init; }

    public bool? IsPrepackagedMeal { get; init; }

    /// <summary>每份的钠，取整之前的值。不要用标签上的数字：标签写 140 mg，实际可能是 144 mg。</summary>
    public decimal? UnroundedSodiumMilligramsPerServing { get; init; }
}

public enum CheckResult { Pass, Fail, NeedsHumanReview }

public sealed record ClaimCheck(
    ClaimSubject Subject,
    CheckResult Result,
    string Explanation,
    IReadOnlyList<Citation> Citations,
    IReadOnlyList<string> NotChecked);
