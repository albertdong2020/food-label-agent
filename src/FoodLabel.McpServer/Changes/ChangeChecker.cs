using System.Globalization;
using FoodLabel.Content;
using FoodLabel.Rules;

namespace FoodLabel.McpServer.Changes;

/// <param name="Allergens">每一种过敏原来源，标签有没有写明。</param>
public sealed record ChangeSide(Product Product, LabelRuleReport Rules, IReadOnlyList<AllergenReport> Allergens);

/// <param name="Before">一般是数字，配料表是文字。</param>
/// <param name="PercentBefore">营养成分表上每份的每日值百分比。只给钠和糖；饱和脂肪和反式脂肪合用一个百分比，其他营养素没有算。</param>
public sealed record ChangedValue(string Field, string Before, string After, decimal? PercentBefore = null, decimal? PercentAfter = null);

/// <param name="SymbolNoLongerRequired">现在的标志列出了、变更前达到门槛、变更后低于门槛的营养素。官方只说"不要求"，要不要拿掉由人判断。</param>
public sealed record ChangeReport(
    string ProductId, IReadOnlyList<ChangedValue> Changed, IReadOnlyList<Nutrient> SymbolNoLongerRequired, ChangeSide Before, ChangeSide After);

/// <summary>用同一套规则，把变更前和变更后各算一遍。只计算，不写入任何地方。</summary>
public static class ChangeChecker
{
    public static ChangeReport Check(Product before, FormulaChange change)
    {
        var after = change.ApplyTo(before);
        var (old, updated) = (Side(before), Side(after));
        return new ChangeReport(before.Id, Differences(before, after).ToList(),
            before.FrontSymbolNutrients.Where(n => OutcomeOf(old, n) == Outcome.MeetsThreshold && OutcomeOf(updated, n) == Outcome.BelowThreshold).ToList(),
            old, updated);
    }

    private static ChangeSide Side(Product p) =>
        new(p, LabelRuleChecker.Check(p), LabelRuleChecker.CheckAllergens(p, Enum.GetValues<AllergenSource>()));

    private static Outcome OutcomeOf(ChangeSide side, Nutrient nutrient) => side.Rules.Nutrients.Single(n => n.Nutrient == nutrient).Outcome;

    private static IEnumerable<ChangedValue> Differences(Product a, Product b)
    {
        (string Field, Func<Product, decimal> Amount, Nutrient? Nutrient)[] amounts =
        [
            ("saturatedFatGrams", p => p.SaturatedFatGrams, null),
            ("transFatGrams", p => p.TransFatGrams, null),
            ("sugarsGrams", p => p.SugarsGrams, Nutrient.Sugars),
            ("sodiumMilligrams", p => p.SodiumMilligrams, Nutrient.Sodium),
            ("unroundedSodiumMilligrams", p => p.UnroundedSodiumMilligrams, null),
            ("calciumMilligrams", p => p.CalciumMilligrams, null)
        ];
        foreach (var (field, amount, nutrient) in amounts.Where(x => x.Amount(a) != x.Amount(b)))
        {
            yield return new ChangedValue(field, Text(amount(a)), Text(amount(b)), Percent(amount(a)), Percent(amount(b)));

            decimal? Percent(decimal value) => nutrient is { } n
                ? NutritionFactsRounding.Percent(value / NutritionSymbolCalculator.DailyValue(n, a.IntendedFor) * 100m) : null;
        }

        if (a.Ingredients.English != b.Ingredients.English) yield return new("ingredients.en-CA", a.Ingredients.English, b.Ingredients.English);
        if (a.Ingredients.French != b.Ingredients.French) yield return new("ingredients.fr-CA", a.Ingredients.French, b.Ingredients.French);
    }

    private static string Text(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
