namespace FoodLabel.Rules;

/// <summary>判断豁免需要的产品数据。null 表示不知道。</summary>
/// <param name="Ingredients">英语配料表，用逗号分开，子配料写在括号里。</param>
public sealed record YogurtFacts(
    IntendedConsumer? IntendedFor, Quantity? ServingSize, Quantity? ReferenceAmount, decimal? CalciumMilligrams, string Ingredients);

public enum ExemptionResult { Exempt, NotExempt, NeedsHumanReview }

/// <param name="CalciumPercent">钙占每日值的百分比，没有取整；null 表示不需要算，或者算不出来。</param>
public sealed record ExemptionCheck(
    Nutrient Nutrient, ExemptionResult Result, decimal? CalciumPercent, string Explanation, IReadOnlyList<Citation> Citations);

/// <summary>
/// 用奶制品做的酸奶，饱和脂肪和糖可以不用标志（FDR B.01.350(9)、(12)）。
/// 规则和依据见 docs/decisions.md 第 27 条。配料名单只收官方写明的，其他一律交给人。
/// </summary>
public static class YogurtExemption
{
    // 指南对 "milk ingredients" 的定义，包括液体、浓缩、干的、冷冻的。
    // 菌种来自指南的酸奶例子：Yogurt (skim milk, cream, bacterial culture)。
    private static readonly string[] Dairy =
    [
        "milk", "skim milk", "partly skimmed milk", "milk powder", "skim milk powder", "cream", "buttermilk", "butter", "milk ingredients",
        "bacterial culture", "bacterial cultures"
    ];

    // B.01.350(9)(b)(i)。只写水果名字才算整块或切开的；果泥、果汁、椰子都不在这里。
    private static readonly string[] Fruits = ["strawberries", "peaches", "mangoes", "blueberries", "raspberries", "cherries"];

    // 指南 5.3.2 列出的例子。
    private static readonly string[] OilsAndNuts = ["olive oil", "canola oil", "sunflower oil", "almonds", "cashews"];
    private static readonly string[] Grains = ["barley", "oats", "quinoa"];

    private static readonly HashSet<string> AllowedForSaturatedFat = [.. Dairy, .. OilsAndNuts];
    private static readonly HashSet<string> AllowedForSugars = [.. Dairy, .. Fruits, .. Grains];

    // 指南的酸奶例子里，让豁免失效的配料。
    private static readonly HashSet<string> LosesSaturatedFat = ["cocoa butter", "unsweetened chocolate", "shredded coconut"];
    private static readonly HashSet<string> LosesSugars = ["sugar", "sugars"];

    public static ExemptionCheck Check(Nutrient nutrient, YogurtFacts yogurt)
    {
        if (nutrient == Nutrient.Sodium)
            return new(nutrient, ExemptionResult.NotExempt, null, "Yogurt has no exemption for sodium", [Citations.YogurtNoSodiumExemption]);

        // 先看配料：只要有一种配料让豁免失效，钙再多也没有用。
        var (allowed, loses, condition) = nutrient == Nutrient.SaturatedFat
            ? (AllowedForSaturatedFat, LosesSaturatedFat, Citations.YogurtSaturatedFatIngredients)
            : (AllowedForSugars, LosesSugars, Citations.YogurtSugarsIngredients);

        var names = IngredientNames(yogurt.Ingredients);
        var losing = names.Where(loses.Contains).ToList();
        if (losing.Count > 0)
            return new(nutrient, ExemptionResult.NotExempt, null, $"The exemption is lost because of these ingredients: {string.Join(", ", losing)}",
                [Citations.YogurtExemption, condition, nutrient == Nutrient.SaturatedFat ? Citations.YogurtExampleSaturatedFat : Citations.YogurtExampleSugars]);

        if (CalciumPercent(yogurt) is not var (percent, threshold, calciumCitation))
            return new(nutrient, ExemptionResult.NeedsHumanReview, null, "The calcium percentage cannot be calculated: the serving size, reference amount or calcium is missing, or the units differ", [Citations.YogurtExemption]);

        List<Citation> citations = [Citations.YogurtExemption, condition, calciumCitation, Citations.CalciumDailyValue(yogurt.IntendedFor!.Value)];
        var calcium = $"Calcium is {percent:0.0}% of the daily value";

        if (percent < threshold)
        {
            citations.Add(Citations.YogurtLowerCalcium);
            // 官方没有写钙的百分比要不要先取整，所以取整后达到 5% 的也交给人。
            return NutritionFactsRounding.Percent(percent) >= 5m
                ? new(nutrient, ExemptionResult.NeedsHumanReview, percent, $"{calcium}, below the {threshold}% in the regulations, but the 5% in SOR/2024-89 may apply", citations)
                : new(nutrient, ExemptionResult.NotExempt, percent, $"{calcium}, below 5%", citations);
        }

        var unknown = names.Count == 0 ? ["(no ingredient list)"] : names.Where(n => !allowed.Contains(n)).ToList();
        return unknown.Count > 0
            ? new(nutrient, ExemptionResult.NeedsHumanReview, percent, $"{calcium}, which reaches {threshold}%, but the official text does not say whether these ingredients affect the exemption: {string.Join(", ", unknown)}", citations)
            : new(nutrient, ExemptionResult.Exempt, percent, $"{calcium}, which reaches {threshold}%, and all ingredients meet the conditions", citations);
    }

    private static (decimal Percent, int Threshold, Citation Citation)? CalciumPercent(YogurtFacts y)
    {
        if (y is not { IntendedFor: { } consumer, ServingSize: { Value: > 0 } serving, ReferenceAmount: { Value: > 0 } reference, CalciumMilligrams: >= 0 and var calcium }
            || serving.Unit != reference.Unit) return null;

        var dailyValue = consumer == IntendedConsumer.ChildrenOneToUnderFourOnly ? 700m : 1300m;
        var basis = Math.Max(serving.Value, reference.Value);
        var percent = calcium * basis * 100m / (serving.Value * dailyValue);
        return reference.Value <= 30m ? (percent, 10, Citations.YogurtCalciumSmall) : (percent, 15, Citations.YogurtExemptionCalcium);
    }

    /// <summary>取出最里层的配料名。"Sugars (sugar)" 得到 sugar；"Chips (sugar, cocoa butter)" 得到两个。</summary>
    private static List<string> IngredientNames(string text)
    {
        List<string> names = [];
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not (',' or '(' or ')')) continue;
            // 左括号前面的是总称，成分写在括号里，所以不取。
            if (i == text.Length || text[i] != '(')
            {
                var name = text[start..i].Trim().ToLowerInvariant();
                if (name.Length > 0) names.Add(name);
            }
            start = i + 1;
        }
        return names.Distinct().ToList();
    }
}
