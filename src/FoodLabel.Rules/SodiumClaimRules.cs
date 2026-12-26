namespace FoodLabel.Rules;

/// <summary>食品本身是否符合钠宣传语的条件（表第 31、32、33 项的第 2 栏）。</summary>
public static class SodiumClaimRules
{
    private const decimal FreeLimit = 5m;
    private const decimal LowLimit = 140m;

    /// <summary>C1，第 31 项。</summary>
    public static ClaimCheck CheckFree(SodiumFacts food)
    {
        const ClaimSubject subject = ClaimSubject.FreeOfSodium;
        var problem = FindProblem(food);
        if (problem is not null) return Review(subject, problem, Citations.SodiumFree);

        // 预包装餐只看每份；其他食品，每参考量和每份都要符合。
        var ok = SodiumPer(food, food.ServingSize!.Value.Value, (sodium, limit) => sodium < limit, FreeLimit)
            && (food.IsPrepackagedMeal!.Value
                || SodiumPer(food, food.ReferenceAmount!.Value.Value, (sodium, limit) => sodium < limit, FreeLimit));

        return ok
            ? new ClaimCheck(subject, CheckResult.Pass, "Sodium is less than 5 mg", [Citations.SodiumFree], [])
            : new ClaimCheck(subject, CheckResult.Fail, "Sodium is not less than 5 mg", [Citations.SodiumFree], []);
    }

    /// <summary>C2，第 32 项。</summary>
    public static ClaimCheck CheckLow(SodiumFacts food)
    {
        const ClaimSubject subject = ClaimSubject.LowInSodium;
        var citation = food.IsPrepackagedMeal == true ? Citations.SodiumLowMeal : Citations.SodiumLow;

        var problem = FindProblem(food);
        if (problem is not null) return Review(subject, problem, citation);

        var serving = food.ServingSize!.Value;
        var reference = food.ReferenceAmount!.Value;

        if (food.IsPrepackagedMeal!.Value)
        {
            return serving.Unit == AmountUnit.Gram
                ? Result(AtMostLow(100m), "per 100 g")
                : Review(subject, "The condition is per 100 g, but the serving size is in mL and the density is unknown", citation);
        }

        if (!AtMostLow(serving.Value)) return Result(false, "per serving");
        if (!AtMostLow(reference.Value)) return Result(false, "per reference amount");
        if (reference.Value > 30m) return Result(true, "per serving and per reference amount");

        // 参考量不超过 30 g 或 30 mL：还要看每 50 g。
        return serving.Unit == AmountUnit.Gram
            ? Result(AtMostLow(50m), "per 50 g")
            : Review(subject, "The reference amount is 30 mL or less, so the condition per 50 g also applies, but the density is unknown", citation);

        bool AtMostLow(decimal amount) => SodiumPer(food, amount, (sodium, limit) => sodium <= limit, LowLimit);

        ClaimCheck Result(bool ok, string per) => new(subject, ok ? CheckResult.Pass : CheckResult.Fail,
            $"Sodium {per} is {(ok ? "at most" : "more than")} 140 mg", [citation], []);
    }

    /// <summary>C3，第 33 项。</summary>
    /// <param name="similarReferenceFood">"同类参考食品"，例如减钠前的同款汤。是否真的同类，由人确认。</param>
    /// <param name="wasModified">是否经过加工、配方调整等，使钠减少。</param>
    public static ClaimCheck CheckReduced(SodiumFacts food, SodiumFacts similarReferenceFood, bool? wasModified)
    {
        const ClaimSubject subject = ClaimSubject.ReducedInSodium;
        IReadOnlyList<Citation> citations = [Citations.SodiumReduced, Citations.SodiumReducedReference];
        IReadOnlyList<string> notChecked = ["Whether the label names the reference food and the difference in sodium (table item 33, column 3)"];

        if (FindProblem(food) is { } foodProblem) return Done(CheckResult.NeedsHumanReview, foodProblem);
        if (FindProblem(similarReferenceFood) is { } referenceProblem)
            return Done(CheckResult.NeedsHumanReview, "Reference food: " + referenceProblem);
        if (wasModified is null) return Done(CheckResult.NeedsHumanReview, "It is unknown whether the food was reformulated or processed differently");
        if (!wasModified.Value) return Done(CheckResult.Fail, "The food was not reformulated or processed differently");

        var referenceIsLow = CheckLow(similarReferenceFood);
        if (referenceIsLow.Result == CheckResult.NeedsHumanReview)
            return Done(CheckResult.NeedsHumanReview, "It is unclear whether the reference food is low in sodium: " + referenceIsLow.Explanation);
        if (referenceIsLow.Result == CheckResult.Pass) return Done(CheckResult.Fail, "The reference food is already low in sodium");

        var perHundredGrams = food.IsPrepackagedMeal!.Value;
        if (perHundredGrams && (food.ServingSize!.Value.Unit != AmountUnit.Gram || similarReferenceFood.ServingSize!.Value.Unit != AmountUnit.Gram))
            return Done(CheckResult.NeedsHumanReview, "The comparison is per 100 g, but the serving size is in mL and the density is unknown");

        var foodAmount = perHundredGrams ? 100m : food.ReferenceAmount!.Value.Value;
        var referenceAmount = perHundredGrams ? 100m : similarReferenceFood.ReferenceAmount!.Value.Value;

        // 要判断 A/a <= 75% × B/b。两边同乘 a × b，全程没有除法，也就没有舍入误差。
        var left = food.UnroundedSodiumMilligramsPerServing!.Value * foodAmount * similarReferenceFood.ServingSize!.Value.Value;
        var right = similarReferenceFood.UnroundedSodiumMilligramsPerServing!.Value * referenceAmount * food.ServingSize!.Value.Value;
        var ok = left <= 0.75m * right;

        return Done(ok ? CheckResult.Pass : CheckResult.Fail, ok ? "Sodium is at least 25% lower" : "Sodium is less than 25% lower");

        ClaimCheck Done(CheckResult result, string explanation) => new(subject, result, explanation, citations, notChecked);
    }

    /// <summary>
    /// 每 <paramref name="amount"/>（g 或 mL）的钠是否符合限量。
    /// "钠 × amount ÷ 份量 与 limit 比较" 改写成 "钠 × amount 与 limit × 份量 比较"，避免除法误差。
    /// </summary>
    private static bool SodiumPer(SodiumFacts food, decimal amount, Func<decimal, decimal, bool> compare, decimal limit) =>
        compare(food.UnroundedSodiumMilligramsPerServing!.Value * amount, limit * food.ServingSize!.Value.Value);

    private static string? FindProblem(SodiumFacts food) => food switch
    {
        { ServingSize: null } => "The serving size is missing",
        { ReferenceAmount: null } => "The reference amount is missing",
        { IsPrepackagedMeal: null } => "It is unknown whether this is a prepackaged meal",
        { ReferenceAmountIsForPreparedFoodOnly: null } => "It is unknown whether the reference amount applies only to the prepared food",
        { UnroundedSodiumMilligramsPerServing: null } => "The unrounded amount of sodium is missing",
        { UnroundedSodiumMilligramsPerServing: < 0 } => "The amount of sodium cannot be negative",
        { ServingSize.Value: <= 0 } or { ReferenceAmount.Value: <= 0 } => "The serving size and reference amount must be greater than 0",
        { ReferenceAmountIsForPreparedFoodOnly: true } => "The reference amount applies only to the prepared food, and the table does not say how to calculate this",
        _ when food.ServingSize.Value.Unit != food.ReferenceAmount.Value.Unit => "The serving size and reference amount use different units and cannot be compared",
        _ => null
    };

    private static ClaimCheck Review(ClaimSubject subject, string explanation, Citation citation) =>
        new(subject, CheckResult.NeedsHumanReview, explanation, [citation], []);
}
