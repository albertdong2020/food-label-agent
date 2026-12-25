namespace FoodLabel.Rules;

public enum Nutrient { SaturatedFat, Sugars, Sodium }

public enum IntendedConsumer
{
    /// <summary>一般产品：B.01.350 表第 2–4 栏，每日值用第 3 栏。</summary>
    ChildrenAndOrAdults,

    /// <summary>只给 1 至未满 4 岁幼儿：B.01.350 表第 5–7 栏，每日值用第 2 栏。</summary>
    ChildrenOneToUnderFourOnly
}

public enum AmountUnit { Gram, Millilitre }

public readonly record struct Quantity(decimal Value, AmountUnit Unit);

/// <summary>
/// 判断标志需要的产品数据。含量是营养成分表上标示的每份含量。
/// null 表示"不知道"，结果会是"需要人判断"；不要用 0 或 false 代替。
/// </summary>
public sealed record ProductFacts
{
    public IntendedConsumer? IntendedFor { get; init; }
    public Quantity? ServingSize { get; init; }
    public Quantity? ReferenceAmount { get; init; }

    /// <summary>是否符合 B.01.001(1) 对 main dish 的定义。</summary>
    public bool? IsMainDish { get; init; }

    /// <summary>产品需要冲调或加料，而且参考量只针对冲调后的食品，见 B.01.350(3)。</summary>
    public bool? ReferenceAmountIsForPreparedFoodOnly { get; init; }

    public decimal? SaturatedFatGrams { get; init; }
    public decimal? SugarsGrams { get; init; }
    public decimal? SodiumMilligrams { get; init; }
}

public enum Outcome { MeetsThreshold, BelowThreshold, NeedsHumanReview }

/// <param name="Amount">用来计算的含量；饱和脂肪和糖的单位是 g，钠是 mg。</param>
/// <param name="PercentDailyValue">取整到 1% 的每日值百分比，用它和门槛比较。</param>
public sealed record NutrientFinding(
    Nutrient Nutrient,
    Outcome Outcome,
    decimal? Amount,
    decimal? PercentDailyValue,
    string Explanation,
    IReadOnlyList<Citation> Citations);

/// <summary>
/// 只回答"含量是否达到标志的门槛"，不是最终的标签结论，因为 <see cref="NotChecked"/> 里的项目还没有检查。
/// </summary>
public sealed record SymbolAssessment(
    Quantity? Basis,
    int? ThresholdPercent,
    IReadOnlyList<NutrientFinding> Findings,
    IReadOnlyList<string> NotChecked)
{
    public bool NeedsHumanReview => Findings.Any(f => f.Outcome == Outcome.NeedsHumanReview);

    public IReadOnlyList<Nutrient> NutrientsMeetingThreshold =>
        Findings.Where(f => f.Outcome == Outcome.MeetsThreshold).Select(f => f.Nutrient).ToList();
}
