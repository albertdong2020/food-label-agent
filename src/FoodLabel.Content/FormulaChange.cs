using FoodLabel.Rules;

namespace FoodLabel.Content;

/// <summary>
/// 配方变更后的新数值，只填变了的字段；null 表示没变。
/// 份量、参考量、标志和文案不在这里，写了会在读取时报错。
/// </summary>
/// <param name="SodiumMilligrams">营养成分表上标示的钠，已取整。</param>
/// <param name="UnroundedSodiumMilligrams">取整前的钠，宣传语的条件用它。</param>
/// <param name="Ingredients">英法两份配料表要一起给。</param>
public sealed record FormulaChange(
    decimal? SaturatedFatGrams = null,
    decimal? TransFatGrams = null,
    decimal? SugarsGrams = null,
    decimal? SodiumMilligrams = null,
    decimal? UnroundedSodiumMilligrams = null,
    decimal? CalciumMilligrams = null,
    Localized<string>? Ingredients = null)
{
    /// <summary>返回变更后的产品，原来的不动。</summary>
    public Product ApplyTo(Product product) => product with
    {
        SaturatedFatGrams = SaturatedFatGrams ?? product.SaturatedFatGrams,
        TransFatGrams = TransFatGrams ?? product.TransFatGrams,
        SugarsGrams = SugarsGrams ?? product.SugarsGrams,
        SodiumMilligrams = SodiumMilligrams ?? product.SodiumMilligrams,
        UnroundedSodiumMilligrams = UnroundedSodiumMilligrams ?? product.UnroundedSodiumMilligrams,
        CalciumMilligrams = CalciumMilligrams ?? product.CalciumMilligrams,
        Ingredients = Ingredients ?? product.Ingredients
    };

    /// <summary>不能用的原因；空的表示可以。文字会返回给调用的人，所以用英语，和其他工具一样。</summary>
    public IReadOnlyList<string> FindProblems(Product product)
    {
        List<string> problems = [];
        decimal?[] amounts = [SaturatedFatGrams, TransFatGrams, SugarsGrams, SodiumMilligrams, UnroundedSodiumMilligrams, CalciumMilligrams];
        if (amounts.Any(a => a < 0)) return ["Amounts cannot be negative."];
        if (Ingredients is { } i && (string.IsNullOrWhiteSpace(i.English) || string.IsNullOrWhiteSpace(i.French)))
            problems.Add("Give the ingredient list in both English and French.");

        var after = ApplyTo(product);
        if (after == product) problems.Add("Nothing changes: every value is the same as the current one.");

        // 小于 5 mg 时，符合"无钠"条件的可以标 0 mg。
        var sodium = NutritionFactsRounding.SodiumMilligrams(after.UnroundedSodiumMilligrams);
        if (after.SodiumMilligrams != sodium && !(after.SodiumMilligrams == 0 && after.UnroundedSodiumMilligrams < 5))
            problems.Add($"sodiumMilligrams is {after.SodiumMilligrams:0.##}, but {after.UnroundedSodiumMilligrams:0.##} mg rounds to {sodium:0.##} mg. Give both sodium values.");

        Check("saturatedFatGrams", SaturatedFatGrams, NutritionFactsRounding.SaturatedFatGrams);
        Check("transFatGrams", TransFatGrams, NutritionFactsRounding.SaturatedFatGrams);
        Check("sugarsGrams", SugarsGrams, NutritionFactsRounding.SugarsGrams);
        return problems;

        void Check(string name, decimal? value, Func<decimal, decimal> round)
        {
            if (value is { } v && round(v) != v) problems.Add($"{name} must be the rounded label value: {v:0.##} rounds to {round(v):0.##}.");
        }
    }
}
