using static FoodLabel.Rules.Tests.TestProducts;

namespace FoodLabel.Rules.Tests;

/// <summary>官方例子：Health Canada 包装正面营养标志指南 Appendix 1，例子 A 到 F。</summary>
public class OfficialExamplesTests
{
    [Fact]
    public void ExampleA_lamb_burger()
    {
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Grams(142), ReferenceAmount = Grams(100),
            SaturatedFatGrams = 10, SugarsGrams = 0, SodiumMilligrams = 390
        });

        Check(result, basis: 142, threshold: 15, saturatedFat: 50, sugars: 0, sodium: 17,
            Nutrient.SaturatedFat, Nutrient.Sodium);
    }

    [Fact]
    public void ExampleB_plant_based_burger()
    {
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Grams(113), ReferenceAmount = Grams(100),
            SaturatedFatGrams = 7, SugarsGrams = 0, SodiumMilligrams = 400
        });

        Check(result, basis: 113, threshold: 15, saturatedFat: 35, sugars: 0, sodium: 17,
            Nutrient.SaturatedFat, Nutrient.Sodium);
    }

    [Fact]
    public void ExampleC_lasagna_uses_reference_amount()
    {
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Grams(227), ReferenceAmount = Grams(300), IsMainDish = true,
            SaturatedFatGrams = 5, SugarsGrams = 1, SodiumMilligrams = 580
        });

        // 指南列出 33.05%、1.32%、33.47%，这里比较取整到 1% 后的值。
        Check(result, basis: 300, threshold: 30, saturatedFat: 33, sugars: 1, sodium: 33,
            Nutrient.SaturatedFat, Nutrient.Sodium);

        // 指南 Table A1.1 的含量；钠从 766.52 mg 取整到 770 mg。
        Assert.Equal(6.61m, Math.Round(result.For(Nutrient.SaturatedFat).Amount!.Value, 2));
        Assert.Equal(1.32m, Math.Round(result.For(Nutrient.Sugars).Amount!.Value, 2));
        Assert.Equal(770m, result.For(Nutrient.Sodium).Amount);
    }

    [Fact]
    public void ExampleD_chocolate_cake_mix()
    {
        // 参考量是"做出 80 g 成品所需的干粉"，指南说它和份量 43 g 相等。
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Grams(43), ReferenceAmount = Grams(43),
            SaturatedFatGrams = 1, SugarsGrams = 18, SodiumMilligrams = 450
        });

        Check(result, basis: 43, threshold: 15, saturatedFat: 5, sugars: 18, sodium: 20,
            Nutrient.Sugars, Nutrient.Sodium);
    }

    [Fact]
    public void ExampleE_toddler_biscuits_need_no_symbol()
    {
        // 已知差异：指南写钠 2%。按现行 Table of Daily Values（1200 mg）是 35 / 1200 = 2.9%，即 3%。
        // 法规引用的表优先于指南里的例子，见 docs/decisions.md 第 1、2 条。结论和指南一致：不需要标志。
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            IntendedFor = IntendedConsumer.ChildrenOneToUnderFourOnly,
            ServingSize = Grams(10), ReferenceAmount = Grams(7),
            SaturatedFatGrams = 0, SugarsGrams = 3, SodiumMilligrams = 35
        });

        Check(result, basis: 10, threshold: 10, saturatedFat: 0, sugars: 6, sodium: 3);
    }

    [Fact]
    public void ExampleF_soy_sauce()
    {
        // 标签没有列出饱和脂肪和糖，只写 "Not a significant source of saturated fat, ... sugars"，所以用 0。
        var result = NutritionSymbolCalculator.Assess(Plain with
        {
            ServingSize = Millilitres(15), ReferenceAmount = Millilitres(15),
            SaturatedFatGrams = 0, SugarsGrams = 0, SodiumMilligrams = 1160
        });

        Check(result, basis: 15, threshold: 10, saturatedFat: 0, sugars: 0, sodium: 50, Nutrient.Sodium);
    }

    private static void Check(SymbolAssessment result, decimal basis, int threshold,
        decimal saturatedFat, decimal sugars, decimal sodium, params Nutrient[] expected)
    {
        Assert.False(result.NeedsHumanReview);
        Assert.Equal(basis, result.Basis!.Value.Value);
        Assert.Equal(threshold, result.ThresholdPercent);
        Assert.Equal(saturatedFat, result.For(Nutrient.SaturatedFat).PercentDailyValue);
        Assert.Equal(sugars, result.For(Nutrient.Sugars).PercentDailyValue);
        Assert.Equal(sodium, result.For(Nutrient.Sodium).PercentDailyValue);
        Assert.Equal(expected, result.NutrientsMeetingThreshold);
    }
}
