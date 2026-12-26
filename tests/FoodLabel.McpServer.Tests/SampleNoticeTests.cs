using System.Text.Json;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.McpServer.Changes;
using FoodLabel.McpServer.Notices;
using FoodLabel.Rules;
using static FoodLabel.McpServer.Notices.NoticeBasis;
using static FoodLabel.McpServer.Notices.NoticeNutrient;

namespace FoodLabel.McpServer.Tests;

/// <summary>给访客选的 3 封示例通知（data/sample-notices.json）。模型读对时，表单要全部填好，规则代码算出的结果要和说好的相同。</summary>
public class SampleNoticeTests
{
    internal sealed record Sample(string Id, string Title, string Text);

    private static readonly IReadOnlyList<Product> Products = McpServerFixture.Files.Select(f => f.Product).ToList();
    private static readonly IngredientCatalog Catalog = new(new RepositoryFiles(McpServerFixture.Root).Ingredients);
    internal static readonly IReadOnlyDictionary<string, Sample> Samples = Load<Sample>("data/sample-notices.json").ToDictionary(s => s.Id);

    [Fact]
    public void Samples_are_short_enough_and_do_not_use_the_products_of_the_eval()
    {
        Assert.Equal(["sodium-up", "new-ingredient", "nothing-affected"], Samples.Keys);
        Assert.All(Samples.Values, s => Assert.InRange(s.Text.Length, 100, Tools.NoticeTools.MaxLength));
        var used = Load<JsonNode>("data/notices/tuning.json").Concat(Load<JsonNode>("data/notices/validation.json")).Concat(Load<JsonNode>("data/notices/round2-tuning.json")).Concat(Load<JsonNode>("data/notices/round2-validation.json")).Select(n => (string?)n["answer"]!["product"]).ToList();
        Assert.Equal(39, used.OfType<string>().Count()); // 真的读到了
        Assert.DoesNotContain(Products.Where(p => used.Contains(p.Id)), p => Samples.Values.Any(s => s.Text.Contains(p.Name.English) || s.Text.Contains(p.Sku)));
    }

    [Fact]
    public void More_sodium_needs_a_symbol_and_ends_the_low_sodium_claim()
    {
        var report = Run("sodium-up", "soup-08", new ReadValue(Sodium, "118", "382", PerServing, "Per 250 mL serving", "Per 250 mL serving, sodium goes from 118 mg to 382 mg."));
        // 和录好的例子、docs/decisions.md 第 44 条是同一个变更。
        Assert.Equal((380m, 382m), (report.After.Product.SodiumMilligrams, report.After.Product.UnroundedSodiumMilligrams));
        Assert.Equal((0, Nutrient.Sodium), (report.Before.Rules.MissingFromSymbol.Count, Assert.Single(report.After.Rules.MissingFromSymbol)));
        Assert.True(Problems(report.After) > Problems(report.Before));
    }

    [Fact]
    public void Whey_brings_milk_that_the_label_does_not_declare()
    {
        var report = Run("new-ingredient", "bar-07", null, new ReadIngredient(NoticeAction.Add, "whey", "The new recipe adds whey, which keeps the bar soft for longer."));
        Assert.EndsWith("Salt, Whey", report.After.Product.Ingredients.English);
        Assert.EndsWith("Sel, Lactosérum", report.After.Product.Ingredients.French);
        var milk = report.After.Allergens.Single(a => a.Source == AllergenSource.Milk);
        Assert.Equal((false, false), (milk.ShownInEnglish, milk.ShownInFrench));
        Assert.Equal(Problems(report.Before), Problems(report.After)); // 只有过敏原这一件事
    }

    [Fact]
    public void A_small_sodium_change_affects_nothing()
    {
        var report = Run("nothing-affected", "cereal-08", new ReadValue(Sodium, "121", "108", PerServing, "Per 30 g serving", "Per 30 g serving, sodium goes from 121 mg to 108 mg."));
        Assert.Equal((110m, 108m), (report.After.Product.SodiumMilligrams, report.After.Product.UnroundedSodiumMilligrams));
        Assert.Empty(report.After.Rules.MissingFromSymbol);
        Assert.Empty(report.After.Rules.SymbolNeedsHumanReview);
        Assert.Empty(report.SymbolNoLongerRequired);
        Assert.Equal(Problems(report.Before), Problems(report.After));
        // 网页和宣传文案都没有提到钠或盐，所以也没有过时的说法。
        var file = McpServerFixture.Files.Single(f => f.Product.Id == "cereal-08");
        Assert.DoesNotContain(["sodium", "salt", "sel ", "salé"], word =>
            file.Pages.Select(p => p.Body).Concat(file.Promos.Select(p => p.Body)).Any(b => $"{b.English} {b.French} ".Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    // ---- 帮手 ----

    /// <summary>通知 → 表单（不能有留空的）→ 规则检查。</summary>
    private static ChangeReport Run(string id, string product, ReadValue? value, params ReadIngredient[] ingredients)
    {
        var form = NoticeChecker.Check(Samples[id].Text, new(true, [Products.Single(p => p.Id == product).Name.English], value is null ? [] : [value], ingredients, []), Products, Catalog.All);
        Assert.Equal((true, product, null), (form.IsNotice, form.Product!.Id, form.Product.Problem));
        Assert.All(form.Values, v => Assert.Null(v.Problem));
        Assert.All(form.Add, a => Assert.Null(a.Problem));
        Assert.Equal((value is null ? 0 : 1, ingredients.Length, 0, 0), (form.Values.Count, form.Add.Count, form.Remove.Count, form.NotHandled.Count));

        var before = Products.Single(p => p.Id == product);
        var sodium = form.Values.SingleOrDefault();
        var list = ingredients.Length == 0 ? null : Catalog.Apply(before, form.Add.Select(a => a.Id!).ToList(), []).Ingredients;
        var change = new FormulaChange(SodiumMilligrams: sodium?.Value, UnroundedSodiumMilligrams: sodium?.Unrounded, Ingredients: list);
        Assert.Empty(change.FindProblems(before));
        return ChangeChecker.Check(before, change);
    }

    /// <summary>标志和宣传语方面，规则代码找到几个问题。</summary>
    private static int Problems(ChangeSide side) => side.Rules.MissingFromSymbol.Count + side.Rules.SymbolNeedsHumanReview.Count
        + side.Rules.ClaimsNotAllowedOnFront.Count + side.Rules.SodiumClaimConditions.Count(c => c.Result != CheckResult.Pass);

    private static List<T> Load<T>(string path) => JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path.Combine(McpServerFixture.Root, path)), ProductFileLoader.Options)!;
}
