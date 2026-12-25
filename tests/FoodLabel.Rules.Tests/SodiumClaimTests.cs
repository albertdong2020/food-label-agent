using static FoodLabel.Rules.Tests.TestProducts;

namespace FoodLabel.Rules.Tests;

/// <summary>非官方：自编测试，只检查代码有没有照官方规则算。</summary>
public class SodiumClaimTests
{
    private static SodiumFacts Food(decimal sodium, decimal serving = 100, decimal reference = 100, bool meal = false) => new()
    {
        ServingSize = Grams(serving),
        ReferenceAmount = Grams(reference),
        ReferenceAmountIsForPreparedFoodOnly = false,
        IsPrepackagedMeal = meal,
        UnroundedSodiumMilligramsPerServing = sodium
    };

    // 参数顺序：钠（mg/份）、份量、参考量、是否预包装餐。InlineData 不支持 decimal，所以用 double 再转换。
    [Theory]
    [InlineData(4.9, 100, 100, false, true)]
    [InlineData(5, 100, 100, false, false)]
    [InlineData(4, 100, 200, false, false)] // 每参考量 8 mg
    [InlineData(4, 200, 100, true, true)]
    [InlineData(4, 100, 200, true, true)]   // 预包装餐只看每份
    public void Free(double sodium, int serving, int reference, bool meal, bool ok) =>
        Assert.Equal(Expected(ok), SodiumClaimRules.CheckFree(Food((decimal)sodium, serving, reference, meal)).Result);

    [Theory]
    [InlineData(140, 100, 100, false, true)]
    [InlineData(140.1, 100, 100, false, false)]
    [InlineData(100, 100, 200, false, false)] // 每参考量 200 mg
    [InlineData(84, 30, 30, false, true)]     // 参考量 30 g：每 50 g 正好 140 mg
    [InlineData(84.1, 30, 30, false, false)]
    [InlineData(100, 31, 31, false, true)]    // 参考量 31 g：不看每 50 g
    [InlineData(420, 300, 300, true, true)]   // 预包装餐：每 100 g 正好 140 mg
    [InlineData(420.1, 300, 300, true, false)]
    public void Low(double sodium, int serving, int reference, bool meal, bool ok) =>
        Assert.Equal(Expected(ok), SodiumClaimRules.CheckLow(Food((decimal)sodium, serving, reference, meal)).Result);

    [Theory]
    [InlineData(750, true)]  // 少 25%
    [InlineData(751, false)] // 少 24.9%
    public void Reduced_needs_25_percent_less(int sodium, bool ok) =>
        Assert.Equal(Expected(ok), SodiumClaimRules.CheckReduced(Food(sodium), Food(1000), wasModified: true).Result);

    [Fact]
    public void Reduced_meal_compares_per_100_grams()
    {
        // 每份 900 mg 对 1000 mg 只少 10%；每 100 g 是 225 mg 对 333 mg，少 32%。
        var check = SodiumClaimRules.CheckReduced(
            Food(900, 400, 300, meal: true), Food(1000, 300, 300, meal: true), wasModified: true);

        Assert.Equal(CheckResult.Pass, check.Result);
    }

    [Fact]
    public void Reduced_fails_when_reference_food_is_low_or_food_was_not_modified()
    {
        Assert.Equal(CheckResult.Fail, SodiumClaimRules.CheckReduced(Food(50), Food(140), wasModified: true).Result);
        Assert.Equal(CheckResult.Fail, SodiumClaimRules.CheckReduced(Food(500), Food(1000), wasModified: false).Result);
    }

    [Fact]
    public void Missing_or_unclear_data_needs_review()
    {
        SodiumFacts[] unclear =
        [
            Food(1) with { ServingSize = null },
            Food(1) with { ReferenceAmount = null },
            Food(1) with { IsPrepackagedMeal = null },
            Food(1) with { ReferenceAmountIsForPreparedFoodOnly = null },
            Food(1) with { ReferenceAmountIsForPreparedFoodOnly = true },
            Food(1) with { UnroundedSodiumMilligramsPerServing = null },
            Food(-1),
            Food(1) with { ServingSize = Grams(0) },
            Food(1) with { ServingSize = Millilitres(100) }
        ];

        Assert.All(unclear, f =>
        {
            Assert.Equal(CheckResult.NeedsHumanReview, SodiumClaimRules.CheckFree(f).Result);
            Assert.Equal(CheckResult.NeedsHumanReview, SodiumClaimRules.CheckLow(f).Result);
            Assert.Equal(CheckResult.NeedsHumanReview, SodiumClaimRules.CheckReduced(f, Food(1000), true).Result);
            Assert.Equal(CheckResult.NeedsHumanReview, SodiumClaimRules.CheckReduced(Food(1), f, true).Result);
        });
        Assert.Equal(CheckResult.NeedsHumanReview, SodiumClaimRules.CheckReduced(Food(1), Food(1000), null).Result);
    }

    [Fact]
    public void Millilitres_cannot_be_checked_per_50_grams()
    {
        var sauce = Food(10) with { ServingSize = Millilitres(15), ReferenceAmount = Millilitres(15) };

        Assert.Equal(CheckResult.NeedsHumanReview, SodiumClaimRules.CheckLow(sauce).Result);
        // 每份已经超标时，不需要密度也能判断。
        Assert.Equal(CheckResult.Fail, SodiumClaimRules.CheckLow(sauce with { UnroundedSodiumMilligramsPerServing = 1160 }).Result);
    }

    [Fact]
    public void Conflict_rule_only_covers_the_principal_display_panel() =>
        Assert.Equal(CheckResult.Pass,
            ClaimRestrictions.CheckAgainstSymbol(ClaimSubject.LowInSodium, onPrincipalDisplayPanel: false, [Nutrient.Sodium]).Result);

    [Theory]
    [InlineData(ClaimSubject.LowInSodium, false)]
    [InlineData(ClaimSubject.ReducedInSodium, false)]
    [InlineData(ClaimSubject.NoAddedSodium, true)]
    [InlineData(ClaimSubject.NoAddedSugars, true)]
    public void Claims_on_food_for_young_children(ClaimSubject claim, bool ok)
    {
        Assert.Equal(Expected(ok), ClaimRestrictions.CheckIntendedConsumer(claim, IntendedConsumer.ChildrenOneToUnderFourOnly).Result);
        Assert.Equal(CheckResult.Pass, ClaimRestrictions.CheckIntendedConsumer(claim, IntendedConsumer.ChildrenAndOrAdults).Result);
        Assert.Equal(CheckResult.NeedsHumanReview, ClaimRestrictions.CheckIntendedConsumer(claim, null).Result);
    }

    [Fact]
    public void Tomato_soup_from_the_plan()
    {
        // docs/01-plan.md：换了汤底，每份的钠从 120 mg 升到 380 mg。
        var before = CheckSoup(120);
        Assert.Empty(before.Symbol);
        Assert.Equal(CheckResult.Pass, before.Low);
        Assert.Equal(CheckResult.Pass, before.Conflict);

        var after = CheckSoup(380);
        Assert.Equal(new[] { Nutrient.Sodium }, after.Symbol);
        Assert.Equal(CheckResult.Fail, after.Low);
        Assert.Equal(CheckResult.Fail, after.Conflict);
    }

    private static (IReadOnlyList<Nutrient> Symbol, CheckResult Low, CheckResult Conflict) CheckSoup(decimal sodium)
    {
        var size = Millilitres(250);
        var symbol = NutritionSymbolCalculator.Assess(
            Plain with { ServingSize = size, ReferenceAmount = size, SodiumMilligrams = sodium }).NutrientsMeetingThreshold;
        var low = SodiumClaimRules.CheckLow(Food(sodium) with { ServingSize = size, ReferenceAmount = size });
        var conflict = ClaimRestrictions.CheckAgainstSymbol(ClaimSubject.LowInSodium, onPrincipalDisplayPanel: true, symbol);
        return (symbol, low.Result, conflict.Result);
    }

    private static CheckResult Expected(bool ok) => ok ? CheckResult.Pass : CheckResult.Fail;
}
