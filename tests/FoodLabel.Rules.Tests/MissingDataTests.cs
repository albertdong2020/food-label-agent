using static FoodLabel.Rules.Tests.TestProducts;

namespace FoodLabel.Rules.Tests;

/// <summary>缺数据或数据不合理时，不猜，交给人。</summary>
public class MissingDataTests
{
    [Fact]
    public void Missing_product_facts_need_review()
    {
        ProductFacts[] incomplete =
        [
            Plain with { IntendedFor = null },
            Plain with { ServingSize = null },
            Plain with { ReferenceAmount = null },
            Plain with { IsMainDish = null },
            Plain with { ReferenceAmountIsForPreparedFoodOnly = null },
            Plain with { ServingSize = Grams(0) },
            Plain with { ServingSize = Millilitres(100) } // 参考量是 g，单位不同
        ];

        Assert.All(incomplete, p =>
            Assert.All(NutritionSymbolCalculator.Assess(p).Findings, f => Assert.Equal(Outcome.NeedsHumanReview, f.Outcome)));
    }

    [Fact]
    public void Missing_nutrient_only_affects_that_nutrient()
    {
        var result = NutritionSymbolCalculator.Assess(Plain with { SugarsGrams = null, SodiumMilligrams = 500 });

        Assert.Equal(Outcome.NeedsHumanReview, result.For(Nutrient.Sugars).Outcome);
        Assert.Equal(Outcome.MeetsThreshold, result.For(Nutrient.Sodium).Outcome);
    }

    [Fact]
    public void Negative_amount_needs_review()
    {
        var result = NutritionSymbolCalculator.Assess(Plain with { SodiumMilligrams = -1 });

        Assert.Equal(Outcome.NeedsHumanReview, result.For(Nutrient.Sodium).Outcome);
    }
}
