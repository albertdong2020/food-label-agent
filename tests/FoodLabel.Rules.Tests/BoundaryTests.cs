using static FoodLabel.Rules.Tests.TestProducts;

namespace FoodLabel.Rules.Tests;

/// <summary>非官方：自编的边界测试，只检查代码有没有照官方规则算。</summary>
public class BoundaryTests
{
    [Theory]
    [InlineData(100, false, 330, false)] // 15% 档：14.3% → 14%
    [InlineData(100, false, 340, true)]  //         14.8% → 15%
    [InlineData(30, false, 210, false)]  // 10% 档：9.1% → 9%
    [InlineData(30, false, 220, true)]   //         9.6% → 10%
    [InlineData(300, true, 670, false)]  // 30% 档：29.1% → 29%
    [InlineData(300, true, 680, true)]   //         29.6% → 30%
    public void Sodium_just_below_and_at_threshold(int grams, bool mainDish, int sodium, bool meets)
    {
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Grams(grams), ReferenceAmount = Grams(grams), IsMainDish = mainDish, SodiumMilligrams = sodium
        });

        Assert.Equal(meets ? Outcome.MeetsThreshold : Outcome.BelowThreshold, result.For(Nutrient.Sodium).Outcome);
    }

    [Theory]
    [InlineData(IntendedConsumer.ChildrenAndOrAdults, false, 30, 10)]
    [InlineData(IntendedConsumer.ChildrenAndOrAdults, false, 31, 15)]
    [InlineData(IntendedConsumer.ChildrenAndOrAdults, true, 199, 15)]
    [InlineData(IntendedConsumer.ChildrenAndOrAdults, true, 200, 30)]
    [InlineData(IntendedConsumer.ChildrenAndOrAdults, false, 200, 15)]
    [InlineData(IntendedConsumer.ChildrenOneToUnderFourOnly, false, 30, 10)]
    [InlineData(IntendedConsumer.ChildrenOneToUnderFourOnly, false, 31, 15)]
    [InlineData(IntendedConsumer.ChildrenOneToUnderFourOnly, true, 169, 15)]
    [InlineData(IntendedConsumer.ChildrenOneToUnderFourOnly, true, 170, 30)]
    public void Threshold_depends_on_reference_amount(IntendedConsumer consumer, bool mainDish, int grams, int expected)
    {
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            IntendedFor = consumer, IsMainDish = mainDish, ServingSize = Grams(grams), ReferenceAmount = Grams(grams)
        });

        Assert.Equal(expected, result.ThresholdPercent);
    }

    [Fact]
    public void Small_reference_amount_keeps_10_percent_when_serving_is_larger()
    {
        // 指南 4.4 的牛肉干：参考量 30 g，份量 45 g。门槛 10%，按 45 g 评估。
        var result = NutritionSymbolCalculator.Assess(Plain with { ServingSize = Grams(45), ReferenceAmount = Grams(30) });

        Assert.Equal(10, result.ThresholdPercent);
        Assert.Equal(45, result.Basis!.Value.Value);
    }

    [Fact]
    public void Prepared_only_reference_amount_uses_serving_for_basis_and_threshold()
    {
        // 假设的产品，只用来检查 B.01.350(3)、(4)。汤粉不属于这种情况：
        // 按参考量表的脚注，干粉的参考量是"做出 250 mL 成品所需的干粉量"。
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Grams(20), ReferenceAmount = Millilitres(250), ReferenceAmountIsForPreparedFoodOnly = true
        });

        Assert.False(result.NeedsHumanReview);
        Assert.Equal(Grams(20), result.Basis);
        Assert.Equal(10, result.ThresholdPercent);
    }

    [Fact]
    public void Two_permitted_methods_that_disagree_go_to_a_person()
    {
        // 每 200 g 含 4 g，换算到 280 g 是 5.6 g：取整前 28%，取整成 6 g 后 30%，门槛 30%。
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Grams(200), ReferenceAmount = Grams(280), IsMainDish = true, SaturatedFatGrams = 4
        });

        Assert.Equal(Outcome.NeedsHumanReview, result.For(Nutrient.SaturatedFat).Outcome);
        Assert.Equal(Outcome.BelowThreshold, result.For(Nutrient.Sodium).Outcome);
    }
}
