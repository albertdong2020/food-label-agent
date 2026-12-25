namespace FoodLabel.Rules.Tests;

internal static class TestProducts
{
    public static Quantity Grams(decimal value) => new(value, AmountUnit.Gram);
    public static Quantity Millilitres(decimal value) => new(value, AmountUnit.Millilitre);

    /// <summary>数据齐全、三种营养素都是 0 的一般产品。各测试只改自己关心的那几项。</summary>
    public static readonly ProductFacts Plain = new()
    {
        IntendedFor = IntendedConsumer.ChildrenAndOrAdults,
        ServingSize = Grams(100),
        ReferenceAmount = Grams(100),
        IsMainDish = false,
        ReferenceAmountIsForPreparedFoodOnly = false,
        SaturatedFatGrams = 0,
        SugarsGrams = 0,
        SodiumMilligrams = 0
    };

    public static NutrientFinding For(this SymbolAssessment assessment, Nutrient nutrient) =>
        assessment.Findings.Single(f => f.Nutrient == nutrient);
}
