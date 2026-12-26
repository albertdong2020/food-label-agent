namespace FoodLabel.Rules;

/// <summary>判断饱和脂肪、糖、钠是否达到包装正面营养标志的门槛（FDR B.01.350）。</summary>
public static class NutritionSymbolCalculator
{
    private static readonly IReadOnlyList<string> NotCheckedYet =
    [
        "Exemptions in FDR B.01.350(5) to (14), except (9) and (12) for yogurt, which are checked",
        "Products that must not carry the symbol: FDR B.01.350(15)",
        "Health Canada interim policies and marketing authorizations, for example the 2025-03-06 policy on granola-type cereals"
    ];

    public static SymbolAssessment Assess(ProductFacts product)
    {
        var problems = FindProblems(product);
        if (problems.Count > 0)
        {
            var explanation = string.Join("; ", problems);
            return new SymbolAssessment(null, null,
                Enum.GetValues<Nutrient>().Select(n => Review(n, explanation, [])).ToList(), NotCheckedYet);
        }

        // FindProblems 已确认下面这些值都不是 null。
        var consumer = product.IntendedFor!.Value;
        var serving = product.ServingSize!.Value;
        var reference = product.ReferenceAmount!.Value;
        var preparedOnly = product.ReferenceAmountIsForPreparedFoodOnly!.Value;

        // R1：取份量和参考量里较大的。R1b：参考量只针对冲调后的食品时，一律用份量。
        var basis = preparedOnly || serving.Value >= reference.Value ? serving : reference;

        // R2、R3：门槛看参考量，不看基准（指南 4.4）；R1b 的情况看份量。
        var (threshold, column) = FindThreshold(preparedOnly ? serving : reference, product.IsMainDish!.Value, consumer);

        List<Citation> shared = preparedOnly
            ? [Citations.PreparedFoodBasis, Citations.PreparedFoodThreshold, Citations.Threshold, column]
            : [Citations.Basis, Citations.Threshold, column];

        var findings = Enum.GetValues<Nutrient>()
            .Select(n => AssessNutrient(n, DeclaredAmount(product, n), serving.Value, basis.Value, threshold, consumer, shared))
            .ToList();

        return new SymbolAssessment(basis, threshold, findings, NotCheckedYet);
    }

    /// <summary>R4：Table of Daily Values 第 1 部分。饱和脂肪用"饱和加反式"的每日值。</summary>
    public static decimal DailyValue(Nutrient nutrient, IntendedConsumer consumer) => (nutrient, consumer) switch
    {
        (Nutrient.SaturatedFat, IntendedConsumer.ChildrenAndOrAdults) => 20m,
        (Nutrient.SaturatedFat, IntendedConsumer.ChildrenOneToUnderFourOnly) => 10m,
        (Nutrient.Sugars, IntendedConsumer.ChildrenAndOrAdults) => 100m,
        (Nutrient.Sugars, IntendedConsumer.ChildrenOneToUnderFourOnly) => 50m,
        (Nutrient.Sodium, IntendedConsumer.ChildrenAndOrAdults) => 2300m,
        (Nutrient.Sodium, IntendedConsumer.ChildrenOneToUnderFourOnly) => 1200m,
        _ => throw new ArgumentOutOfRangeException(nameof(nutrient))
    };

    private static (int Percent, Citation Column) FindThreshold(Quantity quantity, bool isMainDish, IntendedConsumer consumer)
    {
        var toddler = consumer == IntendedConsumer.ChildrenOneToUnderFourOnly;

        if (quantity.Value <= 30m)
            return (10, toddler ? Citations.Column6 : Citations.Column3);

        // 主菜的下限在法规里只以 g 表示。
        if (isMainDish && quantity.Unit == AmountUnit.Gram && quantity.Value >= (toddler ? 170m : 200m))
            return (30, toddler ? Citations.Column7 : Citations.Column4);

        return (15, toddler ? Citations.Column5 : Citations.Column2);
    }

    private static NutrientFinding AssessNutrient(
        Nutrient nutrient, decimal? declared, decimal serving, decimal basis,
        int threshold, IntendedConsumer consumer, List<Citation> shared)
    {
        List<Citation> citations = [.. shared, Citations.DailyValue(nutrient, consumer), Citations.Rounding, Citations.PercentRounding];
        if (nutrient == Nutrient.SaturatedFat)
            citations.Add(Citations.SaturatedFatOnly);

        if (declared is null)
            return Review(nutrient, "The amount in the Nutrition Facts table is missing", citations);
        if (declared < 0)
            return Review(nutrient, "The amount cannot be negative", citations);

        var dailyValue = DailyValue(nutrient, consumer);
        var usesServing = basis == serving;

        // 先乘后除，避免 1/3 这类除不尽的中间结果带来误差。
        var amount = usesServing ? declared.Value : declared.Value * basis / serving;

        if (nutrient == Nutrient.Sodium)
        {
            amount = NutritionFactsRounding.SodiumMilligrams(amount);
            citations.Add(Citations.SodiumAmountRounding);
        }

        var percent = NutritionFactsRounding.Percent(amount / dailyValue * 100m);
        var meets = percent >= threshold;

        // 换算到参考量时，官方允许饱和脂肪和糖用取整前或取整后的含量。两种结论不同，就交给人。
        if (!usesServing && nutrient != Nutrient.Sodium)
        {
            citations.Add(Citations.RoundingChoice);
            var rounded = nutrient == Nutrient.SaturatedFat
                ? NutritionFactsRounding.SaturatedFatGrams(amount)
                : NutritionFactsRounding.SugarsGrams(amount);
            var roundedPercent = NutritionFactsRounding.Percent(rounded / dailyValue * 100m);

            if (roundedPercent >= threshold != meets)
                return new NutrientFinding(nutrient, Outcome.NeedsHumanReview, amount, percent,
                    $"The two official methods give different results: {percent}% before rounding, {roundedPercent}% after rounding, threshold {threshold}%", citations);
        }

        return new NutrientFinding(nutrient, meets ? Outcome.MeetsThreshold : Outcome.BelowThreshold,
            amount, percent, $"{percent}% {(meets ? "≥" : "<")} {threshold}%", citations);
    }

    private static List<string> FindProblems(ProductFacts p)
    {
        List<string> problems = [];
        if (p.IntendedFor is null) problems.Add("The intended consumer is unknown");
        if (p.ServingSize is null) problems.Add("The serving size is missing");
        if (p.ReferenceAmount is null) problems.Add("The reference amount is missing");
        if (p.IsMainDish is null) problems.Add("It is unknown whether this is a main dish");
        if (p.ReferenceAmountIsForPreparedFoodOnly is null) problems.Add("It is unknown whether the reference amount applies only to the prepared food");
        if (p.ServingSize is { Value: <= 0 } || p.ReferenceAmount is { Value: <= 0 }) problems.Add("The serving size and reference amount must be greater than 0");

        // 参考量只针对冲调后的食品时不比较两者，单位可以不同。
        if (p is { ServingSize: { } s, ReferenceAmount: { } r, ReferenceAmountIsForPreparedFoodOnly: false } && s.Unit != r.Unit)
            problems.Add("The serving size and reference amount use different units and cannot be compared");
        return problems;
    }

    private static decimal? DeclaredAmount(ProductFacts p, Nutrient nutrient) => nutrient switch
    {
        Nutrient.SaturatedFat => p.SaturatedFatGrams,
        Nutrient.Sugars => p.SugarsGrams,
        Nutrient.Sodium => p.SodiumMilligrams,
        _ => throw new ArgumentOutOfRangeException(nameof(nutrient))
    };

    private static NutrientFinding Review(Nutrient nutrient, string explanation, IReadOnlyList<Citation> citations) =>
        new(nutrient, Outcome.NeedsHumanReview, null, null, explanation, citations);
}
