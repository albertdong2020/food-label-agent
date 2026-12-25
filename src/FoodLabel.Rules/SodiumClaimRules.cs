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
            ? new ClaimCheck(subject, CheckResult.Pass, "钠 < 5 mg", [Citations.SodiumFree], [])
            : new ClaimCheck(subject, CheckResult.Fail, "钠没有低于 5 mg", [Citations.SodiumFree], []);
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
                ? Result(AtMostLow(100m), "每 100 g")
                : Review(subject, "条件按每 100 g 计算，但份量的单位是 mL，缺少密度", citation);
        }

        if (!AtMostLow(serving.Value)) return Result(false, "每份");
        if (!AtMostLow(reference.Value)) return Result(false, "每参考量");
        if (reference.Value > 30m) return Result(true, "每份和每参考量");

        // 参考量不超过 30 g 或 30 mL：还要看每 50 g。
        return serving.Unit == AmountUnit.Gram
            ? Result(AtMostLow(50m), "每 50 g")
            : Review(subject, "参考量不超过 30 mL，还要看每 50 g，但缺少密度", citation);

        bool AtMostLow(decimal amount) => SodiumPer(food, amount, (sodium, limit) => sodium <= limit, LowLimit);

        ClaimCheck Result(bool ok, string per) => new(subject, ok ? CheckResult.Pass : CheckResult.Fail,
            $"{per}的钠{(ok ? "不超过" : "超过")} 140 mg", [citation], []);
    }

    /// <summary>C3，第 33 项。</summary>
    /// <param name="similarReferenceFood">"同类参考食品"，例如减钠前的同款汤。是否真的同类，由人确认。</param>
    /// <param name="wasModified">是否经过加工、配方调整等，使钠减少。</param>
    public static ClaimCheck CheckReduced(SodiumFacts food, SodiumFacts similarReferenceFood, bool? wasModified)
    {
        const ClaimSubject subject = ClaimSubject.ReducedInSodium;
        IReadOnlyList<Citation> citations = [Citations.SodiumReduced, Citations.SodiumReducedReference];
        IReadOnlyList<string> notChecked = ["标签是否写明参考食品和钠的差别（表第 33 项第 3 栏）"];

        if (FindProblem(food) is { } foodProblem) return Done(CheckResult.NeedsHumanReview, foodProblem);
        if (FindProblem(similarReferenceFood) is { } referenceProblem)
            return Done(CheckResult.NeedsHumanReview, "参考食品：" + referenceProblem);
        if (wasModified is null) return Done(CheckResult.NeedsHumanReview, "不知道是否经过配方或工艺调整");
        if (!wasModified.Value) return Done(CheckResult.Fail, "没有经过配方或工艺调整");

        var referenceIsLow = CheckLow(similarReferenceFood);
        if (referenceIsLow.Result == CheckResult.NeedsHumanReview)
            return Done(CheckResult.NeedsHumanReview, "不能确定参考食品是不是低钠：" + referenceIsLow.Explanation);
        if (referenceIsLow.Result == CheckResult.Pass) return Done(CheckResult.Fail, "参考食品本身已经是低钠");

        var perHundredGrams = food.IsPrepackagedMeal!.Value;
        if (perHundredGrams && (food.ServingSize!.Value.Unit != AmountUnit.Gram || similarReferenceFood.ServingSize!.Value.Unit != AmountUnit.Gram))
            return Done(CheckResult.NeedsHumanReview, "条件按每 100 g 比较，但份量的单位是 mL，缺少密度");

        var foodAmount = perHundredGrams ? 100m : food.ReferenceAmount!.Value.Value;
        var referenceAmount = perHundredGrams ? 100m : similarReferenceFood.ReferenceAmount!.Value.Value;

        // 要判断 A/a <= 75% × B/b。两边同乘 a × b，全程没有除法，也就没有舍入误差。
        var left = food.UnroundedSodiumMilligramsPerServing!.Value * foodAmount * similarReferenceFood.ServingSize!.Value.Value;
        var right = similarReferenceFood.UnroundedSodiumMilligramsPerServing!.Value * referenceAmount * food.ServingSize!.Value.Value;
        var ok = left <= 0.75m * right;

        return Done(ok ? CheckResult.Pass : CheckResult.Fail, ok ? "钠至少少 25%" : "钠减少不到 25%");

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
        { ServingSize: null } => "缺少份量",
        { ReferenceAmount: null } => "缺少参考量",
        { IsPrepackagedMeal: null } => "不知道是不是预包装餐",
        { ReferenceAmountIsForPreparedFoodOnly: null } => "不知道参考量是否只针对冲调后的食品",
        { UnroundedSodiumMilligramsPerServing: null } => "缺少取整前的钠含量",
        { UnroundedSodiumMilligramsPerServing: < 0 } => "钠含量不能是负数",
        { ServingSize.Value: <= 0 } or { ReferenceAmount.Value: <= 0 } => "份量和参考量必须大于 0",
        { ReferenceAmountIsForPreparedFoodOnly: true } => "参考量只针对冲调后的食品，表里没有写明怎么算",
        _ when food.ServingSize.Value.Unit != food.ReferenceAmount.Value.Unit => "份量和参考量的单位不同，不能比较",
        _ => null
    };

    private static ClaimCheck Review(ClaimSubject subject, string explanation, Citation citation) =>
        new(subject, CheckResult.NeedsHumanReview, explanation, [citation], []);
}
