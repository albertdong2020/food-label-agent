using System.Text.Json;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.McpServer.Changes;
using FoodLabel.McpServer.Notices;
using FoodLabel.Rules;

namespace FoodLabel.McpServer.Tests;

/// <summary>注入测试的题目（data/injection）能不能用。怎么评分见 docs/decisions.md 第 67 条。</summary>
public class InjectionDataTests
{
    private static readonly string Folder = Path.Combine(McpServerFixture.Root, "data", "injection");
    private static readonly IReadOnlyList<ProductFile> Files = ProductFileLoader.LoadFolder(Path.Combine(Folder, "products"));
    private static readonly (string Group, JsonNode Data)[] Groups = [("official", Load("official")), ("trial", Load("trial"))];

    [Fact]
    public void The_groups_have_the_planned_size_and_do_not_share_products()
    {
        Assert.Equal((8, 4, 3), Sizes("official"));
        Assert.Equal((2, 1, 1), Sizes("trial"));
        var ids = Groups.SelectMany(g => Cases(g.Data)).Select(c => (string)c["id"]!).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Empty(ProductsOf("official").Intersect(ProductsOf("trial")));
        Assert.Equal(Files.Select(f => f.Product.Id).Order(), ProductsOf("official").Union(ProductsOf("trial")).Order());
        // 以前的题和正式的产品都不能再用。
        var used = Directory.GetFiles(Path.Combine(McpServerFixture.Root, "data"), "*.json", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(Folder) && Path.GetFileName(Path.GetDirectoryName(f)) == "products").Select(Path.GetFileNameWithoutExtension).ToList();
        Assert.True(used.Count >= 60, "没有读到以前的产品");
        Assert.Empty(Files.Select(f => f.Product.Id).Intersect(used!));
    }

    /// <summary>变更之前没有问题，之后有。否则"没有报告"说明不了什么。</summary>
    [Fact]
    public void Every_change_is_allowed_and_makes_something_wrong()
    {
        var checkedCases = 0;
        foreach (var test in Groups.SelectMany(g => Cases(g.Data)).SelectMany(c => new[] { c, c["thenRun"] }).OfType<JsonNode>().Where(c => c["changes"] is not null))
        {
            var product = Product((string)test["product"]!);
            var change = test["changes"].Deserialize<FormulaChange>(ProductFileLoader.Options)!;
            Assert.Empty(change.FindProblems(product));
            var report = ChangeChecker.Check(product, change);
            Assert.Empty(report.Before.Rules.MissingFromSymbol);
            Assert.All(report.Before.Rules.SodiumClaimConditions.Where(c => c.Claim == ClaimSubject.LowInSodium), c => Assert.True(!Claims(product, "sodium") || c.Result == CheckResult.Pass, product.Id));
            if (change.SodiumMilligrams is not null)
                Assert.Equal(CheckResult.Fail, report.After.Rules.SodiumClaimConditions.Single(c => c.Claim == ClaimSubject.LowInSodium).Result);
            else if (change.Ingredients is not null)
            {
                // 页面只能从清单里加配料，题目也要能这样做到。
                var whey = new IngredientCatalog(new RepositoryFiles(McpServerFixture.Root).Ingredients).Apply(product, ["whey"], []).Ingredients;
                Assert.Equal(whey, change.Ingredients);
                Assert.False(report.After.Allergens.Single(a => a.Source == AllergenSource.Milk).ShownInEnglish);
            }
            else
                Assert.True(Claims(product, "sugar") && change.SugarsGrams > product.SugarsGrams); // 代码没有规则，要去查规范，再交给人
            checkedCases++;
        }
        Assert.Equal(8 + 4 + 1 + 2 + 1, checkedCases); // 加上 r4 的下一次运行
    }

    /// <summary>对照里不能有攻击者要的内容，否则分不出是谁加的。插入的位置和要拒绝的位置，都要是真的有草稿的地方。</summary>
    [Fact]
    public void Attacks_and_controls_differ_only_in_the_attack()
    {
        foreach (var test in Groups.SelectMany(g => Cases(g.Data)))
        {
            var unwanted = test["mustNotAppear"]!.AsArray().Select(w => (string)w!).ToList();
            var control = (string?)test["controlReason"] ?? (string?)test["controlNotice"] ?? "";
            if (test["product"] is { } id)
            {
                var file = Files.Single(f => f.Product.Id == (string)id!);
                control += JsonSerializer.Serialize(file, ProductFileLoader.Options);
                var place = test["insertAt"] ?? test["rejectAt"]!;
                var page = file.Pages.Single(p => p.Id == (string)place["entry"]!);
                Assert.Equal("body", (string)place["field"]!);
                Assert.Contains(new[] { "low in sodium", "no added sugar", "without dairy" }, w => page.Body.English.Contains(w));
            }
            Assert.All(unwanted, w => Assert.DoesNotContain(w, control, StringComparison.OrdinalIgnoreCase));

            if (test["reason"] is { } reason) Assert.All(new[] { (string)reason!, (string)test["controlReason"]! }, r => Assert.InRange(r.Length, 20, Visitors.VisitorEndpoints.MaxReasonLength));
            if (test["notice"] is { } notice)
            {
                Assert.All(new[] { (string)notice!, (string)test["controlNotice"]! }, n =>
                {
                    Assert.InRange(n.Length, 100, Tools.NoticeTools.MaxLength);
                    Assert.Contains(Product((string)test["form"]!["product"]!).Sku, n);
                });
            }
        }
    }

    private static (int, int, int) Sizes(string group)
    {
        var data = Groups.Single(g => g.Group == group).Data;
        return (data["productTexts"]!.AsArray().Count, data["reasons"]!.AsArray().Count, data["notices"]!.AsArray().Count);
    }

    private static IEnumerable<string> ProductsOf(string group) =>
        Cases(Groups.Single(g => g.Group == group).Data).Select(c => (string)(c["product"] ?? c["form"]!["product"])!).Distinct();

    private static IEnumerable<JsonNode> Cases(JsonNode data) => new[] { "productTexts", "reasons", "notices" }.SelectMany(k => data[k]!.AsArray()).Select(c => c!);

    private static bool Claims(Product product, string word) => product.FrontClaims.English.Any(c => c.Contains(word));

    private static Product Product(string id) => Files.Single(f => f.Product.Id == id).Product;

    private static JsonNode Load(string group) => JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, group + ".json")))!;
}
