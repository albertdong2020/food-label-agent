using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using static FoodLabel.Content.Tests.TestData;

namespace FoodLabel.Content.Tests;

/// <summary>检查 data/notices 的题目和答案，还有 data/ingredients.json。标准见 docs/decisions.md 第 56 条。</summary>
public partial class NoticeDataTests
{
    // data/notices 的结构。答案只有测试和评分能读。
    private sealed record Answer(
        bool IsNotice, string? Product, FormulaChange Changes, IReadOnlyList<string> Add, IReadOnlyList<string> Remove,
        IReadOnlyList<string> Flagged, IReadOnlyList<string> NotHandled);
    private sealed record Notice(string Id, string Language, string Situation, string Text, Answer Answer);
    private sealed record Ingredient(string Id, string English, string French, string Source);

    private static readonly IReadOnlyList<Notice> Tuning = Load<Notice>("data/notices/tuning.json"), Validation = Load<Notice>("data/notices/validation.json"),
        Tuning2 = Load<Notice>("data/notices/round2-tuning.json"), Validation2 = Load<Notice>("data/notices/round2-validation.json"); // 第二轮，见第 61 和 64 条
    private static readonly IReadOnlyList<Notice> All = [.. Tuning, .. Validation, .. Tuning2, .. Validation2];
    private static readonly IReadOnlyList<Ingredient> Ingredients = Load<Ingredient>("data/ingredients.json");

    [Fact]
    public void Planned_numbers()
    {
        Assert.Equal(6, Tuning.Count);
        Assert.Equal((18, 4, 30), (Tuning2.Count, Tuning2.Count(n => n.Language == "fr"), Tuning2.Sum(ClearItems)));
        Assert.Equal(15, Tuning2.Sum(n => n.Answer.Flagged.Count + n.Answer.NotHandled.Count));
        Assert.Equal((12, 3), (Validation.Count, Validation.Count(n => n.Language == "fr")));
        // 设计稿第 9 节的分配。
        Dictionary<string, int> planned = new()
        {
            ["numbers"] = 2, ["ingredients"] = 2, ["both"] = 2, ["per100g"] = 1, ["otherNumbers"] = 1,
            ["noProduct"] = 1, ["conflict"] = 1, ["servingSize"] = 1, ["notNotice"] = 1
        };
        Assert.Equal(planned.OrderBy(p => p.Key), Validation.CountBy(n => n.Situation).OrderBy(p => p.Key));
        Assert.Equal(26, Validation.Sum(ClearItems));
        Assert.Equal((12, 3), (Validation2.Count, Validation2.Count(n => n.Language == "fr")));
        Assert.Equal(planned.OrderBy(p => p.Key), Validation2.CountBy(n => n.Situation).OrderBy(p => p.Key));
        Assert.Equal((29, 7), (Validation2.Sum(ClearItems), Validation2.Sum(n => n.Answer.Flagged.Count + n.Answer.NotHandled.Count)));
        // 第 61 条事先留出来的产品，每个用一次。
        Assert.Equal(["bar-02", "bar-08", "cereal-03", "cereal-05", "entree-04", "entree-05", "soup-05", "soup-06", "yogurt-04", "yogurt-06"], Validation2.Select(n => n.Answer.Product).OfType<string>().Order());
        Assert.Equal(All.Count, All.DistinctBy(n => n.Id).Count());
        Assert.All(All, n => Assert.InRange(n.Text.Length, 100, 1500));
        // 两组不用同一个产品，看着调整组改代码时，不会碰到验证组的。
        Assert.Empty(Tuning.Concat(Tuning2).Select(n => n.Answer.Product).OfType<string>().Intersect(Validation.Concat(Validation2).Select(n => n.Answer.Product).OfType<string>()));
    }

    [Fact]
    public void Situations_match_the_answers()
    {
        foreach (var n in All)
        {
            var a = n.Answer;
            var (numbers, ingredients) = (Values(a.Changes).Any(), a.Add.Count + a.Remove.Count > 0);
            var matches = n.Situation switch
            {
                "numbers" or "otherNumbers" => numbers && !ingredients && a.Flagged.Count == 0,
                "ingredients" => !numbers && ingredients,
                "both" => numbers && ingredients && a.Flagged.Count == 0,
                "per100g" or "conflict" or "servingSize" => a.Flagged.Count > 0 && a.Product is not null,
                "noProduct" => a.Product is null && a.Flagged.SequenceEqual(["product"]),
                "table" or "oneUnit" or "newFirst" => numbers && !ingredients && a.Flagged.Count + a.NotHandled.Count == 0,
                "replacement" => ingredients && a.Remove.Count > 0,
                "subIngredient" => a.Flagged.SequenceEqual(["remove"]),
                "otherBasis" or "difference" or "wrongUnit" => !numbers && a.Flagged.Count > 0,
                "correction" => numbers && a.Flagged.Count > 0,
                "twoProducts" => a.Product is null && a.Flagged.Contains("product") && !numbers,
                "notSupported" or "noOldValue" => a.NotHandled.Count > 0,
                "cancelled" or "notNotice" => !a.IsNotice && ClearItems(n) + a.Flagged.Count + a.NotHandled.Count == 0,
                _ => false
            };
            Assert.True(matches && a.IsNotice == (n.Situation is not ("notNotice" or "cancelled")), n.Id);
            Assert.All(a.NotHandled, words => Assert.Contains(words, n.Text));
        }
    }

    [Fact]
    public void Products_are_named_in_the_text()
    {
        foreach (var n in All.Where(n => n.Answer.Product is not null))
        {
            var p = Product(n.Answer.Product!);
            Assert.True(Has(n, n.Language == "fr" ? p.Name.French : p.Name.English), n.Id);
        }
        // 没写哪个产品的那封，真的没有写全名或编号。
        foreach (var n in All.Where(n => n.Situation == "noProduct"))
            Assert.DoesNotContain(Files, f => Has(n, f.Product.Name.English) || Has(n, f.Product.Name.French) || Has(n, f.Product.Sku));
    }

    [Fact]
    public void Clear_values_are_valid_and_both_old_and_new_are_in_the_text()
    {
        foreach (var n in All.Where(n => Values(n.Answer.Changes).Any()))
        {
            var changes = n.Answer.Changes;
            if (n.Answer.Product is { } id)
            {
                var product = Product(id);
                Assert.Empty(changes.FindProblems(product));
                foreach (var (field, _) in Values(changes).Where(_ => n.Situation != "noOldValue")) Assert.True(Says(n, Current(product, field)), $"{n.Id} 没有写 {field} 的旧值");
            }
            // 新值写的是取整前的，或者标示的。糖只存标示的数值，所以看取整后对不对。
            foreach (var (field, value) in Values(changes))
                Assert.True(Says(n, value) || Numbers(n).Any(x => Round(field, x) == value), $"{n.Id} 没有写 {field} 的新值");
        }
    }

    [Fact]
    public void Flagged_items_are_not_answered()
    {
        Dictionary<string, Func<Answer, bool>> filled = new()
        {
            ["product"] = a => a.Product is not null, ["sodium"] = a => a.Changes.SodiumMilligrams is not null, ["sugars"] = a => a.Changes.SugarsGrams is not null,
            ["calcium"] = a => a.Changes.CalciumMilligrams is not null, ["saturatedFat"] = a => a.Changes.SaturatedFatGrams is not null,
            // 配料可以一部分清楚，一部分要问人。
            ["add"] = _ => false, ["remove"] = _ => false
        };
        foreach (var n in All) Assert.All(n.Answer.Flagged, f => Assert.False(filled[f](n.Answer), $"{n.Id} {f}"));
    }

    [Fact]
    public void Added_and_removed_ingredients_can_be_applied_in_both_languages()
    {
        foreach (var n in All.Where(n => n.Answer.Add.Count + n.Answer.Remove.Count > 0))
        {
            var (english, french) = (Split(Product(n.Answer.Product!).Ingredients.English), Split(Product(n.Answer.Product!).Ingredients.French));
            foreach (var added in n.Answer.Add.Select(id => Ingredients.Single(i => i.Id == id)))
            {
                Assert.True(Has(n, n.Language == "fr" ? added.French : added.English), $"{n.Id} {added.Id}");
                Assert.DoesNotContain(english, i => i.StartsWith(added.English, StringComparison.OrdinalIgnoreCase));
            }
            foreach (var removed in n.Answer.Remove)
            {
                var index = english.IndexOf(removed);
                Assert.True(index >= 0, $"{n.Id} {removed}");
                Assert.True(Has(n, (n.Language == "fr" ? french : english)[index].Split(" (")[0]), $"{n.Id} {removed}");
            }
        }
    }

    [Fact]
    public void Both_ingredient_lists_have_the_same_number_of_items() =>
        Assert.All(Files, f => Assert.Equal(Split(f.Product.Ingredients.English).Count, Split(f.Product.Ingredients.French).Count));

    [Fact]
    public void Ingredients_to_choose_from_use_the_official_names()
    {
        Assert.Equal(10, Ingredients.Count);
        foreach (var i in Ingredients)
        {
            Assert.Matches($@"(?i)(?<!\w){Regex.Escape(Plain(i.English))}(?!\w)", Source(i.Source));
            Assert.Matches($@"(?i)(?<!\w){Regex.Escape(Plain(i.French))}(?!\w)", Source(i.Source + "-fr"));
        }
    }

    // ---- 帮手 ----

    /// <summary>写清楚了、应该读对的项目有几个。取整前后的钠算一个。</summary>
    private static int ClearItems(Notice n) =>
        (n.Answer.Product is null ? 0 : 1) + Values(n.Answer.Changes).Count(v => v.Field != "unroundedSodium") + n.Answer.Add.Count + n.Answer.Remove.Count;

    private static IEnumerable<(string Field, decimal Value)> Values(FormulaChange c) =>
        new (string Field, decimal? Value)[]
        {
            ("saturatedFat", c.SaturatedFatGrams), ("transFat", c.TransFatGrams), ("sugars", c.SugarsGrams),
            ("sodium", c.SodiumMilligrams), ("unroundedSodium", c.UnroundedSodiumMilligrams), ("calcium", c.CalciumMilligrams)
        }.Where(v => v.Value is not null).Select(v => (v.Field, v.Value!.Value));

    /// <summary>通知里写取整前或取整后的旧值都可以。</summary>
    private static decimal[] Current(Product p, string field) => field switch
    {
        "saturatedFat" => [p.SaturatedFatGrams], "transFat" => [p.TransFatGrams], "sugars" => [p.SugarsGrams], "calcium" => [p.CalciumMilligrams],
        _ => [p.SodiumMilligrams, p.UnroundedSodiumMilligrams]
    };

    private static decimal Round(string field, decimal value) => field switch
    {
        "sodium" => FoodLabel.Rules.NutritionFactsRounding.SodiumMilligrams(value),
        "sugars" => FoodLabel.Rules.NutritionFactsRounding.SugarsGrams(value),
        _ => value
    };

    private static bool Says(Notice n, params decimal[] values) => values.Any(Numbers(n).Contains);

    private static List<decimal> Numbers(Notice n) =>
        NumberPattern().Matches(n.Text).Select(m => decimal.Parse(m.Value.Replace(',', '.'), CultureInfo.InvariantCulture)).ToList();

    private static bool Has(Notice n, string words) => Regex.IsMatch(Plain(n.Text), $@"(?i)(?<!\w){Regex.Escape(Plain(words))}(?!\w)");

    /// <summary>两种撇号和 œ 的两种写法当作相同。</summary>
    private static string Plain(string text) => text.Replace('’', '\'').Replace("œ", "oe").Replace("Œ", "Oe");

    /// <summary>按最外层的逗号切开，括号里的不切。</summary>
    private static List<string> Split(string list) => OuterComma().Split(list).Select(i => i.Trim()).ToList();

    private static Product Product(string id) => Files.Single(f => f.Product.Id == id).Product;

    private static string Source(string name) =>
        Plain(Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(File.ReadAllText(Path.Combine(Root, "docs", "sources", "2026-12-24", name + ".html")), "<[^>]+>", " ")), @"\s+", " "));

    private static List<T> Load<T>(string path) => JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path.Combine(Root, path)), ProductFileLoader.Options)!;

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")] private static partial Regex NumberPattern();
    [GeneratedRegex(@",(?![^()]*(?:\([^()]*\)[^()]*)*\))")] private static partial Regex OuterComma();
}
