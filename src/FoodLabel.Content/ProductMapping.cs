using FoodLabel.Rules;

namespace FoodLabel.Content;

/// <summary>把产品内容转换成规则计算需要的数据。</summary>
public static class ProductMapping
{
    public static ProductFacts ToProductFacts(this Product p) => new()
    {
        IntendedFor = p.IntendedFor,
        ServingSize = ServingSize(p),
        ReferenceAmount = ReferenceAmount(p),
        IsMainDish = p.IsMainDish,
        ReferenceAmountIsForPreparedFoodOnly = p.ReferenceAmountIsForPreparedFoodOnly,
        SaturatedFatGrams = p.SaturatedFatGrams,
        SugarsGrams = p.SugarsGrams,
        SodiumMilligrams = p.SodiumMilligrams
    };

    public static SodiumFacts ToSodiumFacts(this Product p) => new()
    {
        ServingSize = ServingSize(p),
        ReferenceAmount = ReferenceAmount(p),
        ReferenceAmountIsForPreparedFoodOnly = p.ReferenceAmountIsForPreparedFoodOnly,
        IsPrepackagedMeal = p.IsPrepackagedMeal,
        UnroundedSodiumMilligramsPerServing = p.UnroundedSodiumMilligrams
    };

    /// <summary>不是酸奶就是 null。</summary>
    public static YogurtFacts? ToYogurtFacts(this Product p) => p.Category == ProductCategory.Yogurt
        ? new(p.IntendedFor, ServingSize(p), ReferenceAmount(p), p.CalciumMilligrams, p.Ingredients.English)
        : null;

    /// <summary>只检查达到门槛的营养素，没达到就不需要豁免。</summary>
    public static IReadOnlyList<ExemptionCheck> CheckExemptions(this Product p, SymbolAssessment assessment) =>
        p.ToYogurtFacts() is { } yogurt ? assessment.NutrientsMeetingThreshold.Select(n => YogurtExemption.Check(n, yogurt)).ToList() : [];

    public static AllergenCheck CheckAllergen(this Product p, AllergenSource source) =>
        AllergenSources.Check(source, [p.Ingredients.English, p.AllergenStatement.English], [p.Ingredients.French, p.AllergenStatement.French]);

    private static Quantity ServingSize(Product p) => new(p.ServingSizeValue, ParseUnit(p.ServingSizeUnit));

    private static Quantity ReferenceAmount(Product p) => new(p.ReferenceAmountValue, ParseUnit(p.ReferenceAmountUnit));

    private static AmountUnit ParseUnit(string unit) => unit switch
    {
        "g" => AmountUnit.Gram,
        "mL" => AmountUnit.Millilitre,
        _ => throw new InvalidDataException($"单位只能是 g 或 mL，不能是 {unit}")
    };
}
