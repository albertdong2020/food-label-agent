using static FoodLabel.Rules.Tests.TestProducts;

namespace FoodLabel.Rules.Tests;

/// <summary>规则和标准见 docs/decisions.md 第 27 条。</summary>
public class YogurtExemptionTests
{
    private static readonly YogurtFacts Plain = new(
        IntendedConsumer.ChildrenAndOrAdults, Grams(115), Grams(115), 200, "Milk, Cream, Bacterial cultures");

    /// <summary>官方例子，指南 5.3.2.2，配料一字不改。例子没有写钙，这里给够，证明钙够了也没有用。</summary>
    [Theory]
    [InlineData(Nutrient.SaturatedFat)]
    [InlineData(Nutrient.Sugars)]
    public void Official_example_loses_both_exemptions(Nutrient nutrient)
    {
        const string ingredients = "Yogurt (skim milk, cream, bacterial culture), "
            + "Milk chocolate chips (sugar, cocoa butter, unsweetened chocolate, milk ingredients, soy lecithin, vanilla extract), "
            + "Shredded coconut preparation (sugar, water, shredded coconut, rice starch, natural flavour, pectin, citric acid)";

        Assert.Equal(ExemptionResult.NotExempt, YogurtExemption.Check(nutrient, Plain with { Ingredients = ingredients }).Result);
    }

    // 以下是自编的测试，只检查代码有没有照规则做。

    [Theory]
    [InlineData("Milk, Cream, Skim milk powder, Bacterial cultures", ExemptionResult.Exempt, ExemptionResult.Exempt)]
    [InlineData("Milk, Sugars (sugar), Bacterial cultures", ExemptionResult.NeedsHumanReview, ExemptionResult.NotExempt)]
    [InlineData("Milk, Mangoes, Bacterial cultures", ExemptionResult.NeedsHumanReview, ExemptionResult.Exempt)]
    [InlineData("Milk, Mango purée, Bacterial cultures", ExemptionResult.NeedsHumanReview, ExemptionResult.NeedsHumanReview)]
    [InlineData("Milk, Strawberries (strawberries, sugar)", ExemptionResult.NeedsHumanReview, ExemptionResult.NotExempt)]
    [InlineData("Milk, Shredded coconut", ExemptionResult.NotExempt, ExemptionResult.NeedsHumanReview)]
    [InlineData("Milk, Something new", ExemptionResult.NeedsHumanReview, ExemptionResult.NeedsHumanReview)]
    [InlineData("", ExemptionResult.NeedsHumanReview, ExemptionResult.NeedsHumanReview)]
    public void Ingredients_decide_per_nutrient(string ingredients, ExemptionResult saturatedFat, ExemptionResult sugars)
    {
        Assert.Equal(saturatedFat, YogurtExemption.Check(Nutrient.SaturatedFat, Plain with { Ingredients = ingredients }).Result);
        Assert.Equal(sugars, YogurtExemption.Check(Nutrient.Sugars, Plain with { Ingredients = ingredients }).Result);
    }

    [Theory]
    [InlineData(115, 195, ExemptionResult.Exempt)]             // 正好 15%
    [InlineData(115, 194.9, ExemptionResult.NeedsHumanReview)]
    [InlineData(115, 65, ExemptionResult.NeedsHumanReview)]    // 正好 5%
    [InlineData(115, 58, ExemptionResult.NotExempt)]           // 4.46%，取整后是 4%
    [InlineData(30, 130, ExemptionResult.Exempt)]              // 参考量 30 g：正好 10%
    [InlineData(30, 129, ExemptionResult.NeedsHumanReview)]
    public void Calcium_just_below_and_at_the_thresholds(int grams, decimal calcium, ExemptionResult expected) =>
        Assert.Equal(expected, YogurtExemption.Check(Nutrient.Sugars, Plain with
        {
            ServingSize = Grams(grams), ReferenceAmount = Grams(grams), CalciumMilligrams = calcium
        }).Result);

    [Fact]
    public void Calcium_uses_the_larger_amount_and_the_right_daily_value()
    {
        // 每份 100 g 含 170 mg，换算到参考量 115 g 是 195.5 mg，刚过 15%。
        Assert.Equal(ExemptionResult.Exempt, YogurtExemption.Check(Nutrient.Sugars, Plain with { ServingSize = Grams(100), CalciumMilligrams = 170 }).Result);
        // 幼儿产品的每日值是 700 mg，105 mg 正好 15%。
        Assert.Equal(15m, YogurtExemption.Check(Nutrient.Sugars, Plain with
        {
            IntendedFor = IntendedConsumer.ChildrenOneToUnderFourOnly, CalciumMilligrams = 105
        }).CalciumPercent);
    }

    [Fact]
    public void Sodium_is_never_exempt() => Assert.Equal(ExemptionResult.NotExempt, YogurtExemption.Check(Nutrient.Sodium, Plain).Result);

    [Fact]
    public void Missing_data_needs_a_person()
    {
        YogurtFacts[] incomplete =
        [
            Plain with { CalciumMilligrams = null }, Plain with { ServingSize = null }, Plain with { IntendedFor = null },
            Plain with { ServingSize = Millilitres(115) }
        ];
        Assert.All(incomplete, y => Assert.Equal(ExemptionResult.NeedsHumanReview, YogurtExemption.Check(Nutrient.Sugars, y).Result));
    }

    [Fact]
    public void Every_result_has_official_quotes() => Assert.All(
        from n in Enum.GetValues<Nutrient>()
        from i in new[] { "Milk", "Milk, Sugar", "Milk, Shredded coconut", "Something" }
        from c in new decimal?[] { null, 10, 100, 300 }
        select YogurtExemption.Check(n, Plain with { Ingredients = i, CalciumMilligrams = c }),
        check => Assert.True(check.Citations.Count > 0 && check.Citations.All(Citations.All().Contains)));
}
