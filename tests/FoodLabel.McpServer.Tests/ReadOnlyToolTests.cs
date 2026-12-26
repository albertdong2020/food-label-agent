using System.Text.Json;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.Rules;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

public class ReadOnlyToolTests(McpServerFixture server) : IClassFixture<McpServerFixture>
{
    [Fact]
    public async Task Offers_thirteen_tools_and_none_of_them_approves()
    {
        await using var client = await server.ConnectAsync();
        var tools = await client.ListToolsAsync();

        Assert.Equal(["check_allergen_sources", "check_change", "check_label_rules", "check_notice", "find_mentions", "get_company_rules", "get_product_content", "get_proposal", "get_source_versions", "list_products", "propose_change", "propose_company_rule", "search_regulations"], tools.Select(t => t.Name).Order());
        Assert.All(tools, t => Assert.Equal(!t.Name.StartsWith("propose_"), t.ProtocolTool.Annotations?.ReadOnlyHint));
        Assert.All(tools, t => Assert.False(string.IsNullOrWhiteSpace(t.Description), t.Name));
    }

    [Fact]
    public async Task Lists_all_products()
    {
        var products = JsonNode.Parse(await CallAsync("list_products"))!.AsArray();

        Assert.Equal(40, products.Count);
        Assert.Contains(products, p => (string)p!["id"]! == "soup-01" && (string)p["name"]! == "Tomato soup");
    }

    [Fact]
    public async Task Content_is_the_same_as_in_the_repository()
    {
        // 走完一整圈：仓库 → 导入的格式 → Contentful → server → 工具的返回值。
        foreach (var file in McpServerFixture.Files)
        {
            var content = JsonNode.Parse(await CallAsync("get_product_content", ("productId", file.Product.Id)))!;

            Assert.True(JsonNode.DeepEquals(ToJson(file.Product), content["product"]), file.Product.Id);
            Assert.True(JsonNode.DeepEquals(ToJson(file.Promos), content["promos"]), file.Product.Id);
            // 食谱可能写在别的产品的文件里，但提到了这个产品。
            var pages = McpServerFixture.Files.SelectMany(f => f.Pages).Where(p => p.Products.Contains(file.Product.Id)).Select(p => p.Id).Order();
            Assert.Equal(pages, content["pages"]!.AsArray().Select(p => (string)p!["id"]!).Order());
        }
    }

    [Fact]
    public async Task Rule_results_are_the_same_as_calling_the_rules_directly()
    {
        foreach (var product in McpServerFixture.Files.Select(f => f.Product))
        {
            var report = JsonNode.Parse(await CallAsync("check_label_rules", ("productId", product.Id)))!;
            var expected = NutritionSymbolCalculator.Assess(product.ToProductFacts());

            Assert.Equal(expected.ThresholdPercent, (int?)report["thresholdPercent"]);
            Assert.Equal(expected.Findings.Select(f => (f.Nutrient.ToString(), f.Outcome.ToString(), f.PercentDailyValue)),
                report["nutrients"]!.AsArray().Select(n => ((string)n!["nutrient"]!, (string)n["outcome"]!, (decimal?)n["percentDailyValue"])));
            var exemptions = product.CheckExemptions(expected);
            Assert.Equal(exemptions.Select(e => (e.Nutrient.ToString(), e.Result.ToString())),
                report["exemptions"]!.AsArray().Select(e => ((string)e!["nutrient"]!, (string)e["result"]!)));
            var settled = exemptions.Where(e => e.Result != ExemptionResult.NotExempt).Select(e => e.Nutrient);
            Assert.Equal(expected.NutrientsMeetingThreshold.Except(product.FrontSymbolNutrients).Except(settled).Select(n => n.ToString()),
                report["missingFromSymbol"]!.AsArray().Select(n => (string)n!));

            var conditions = report["sodiumClaimConditions"]!.AsArray().ToDictionary(c => (string)c!["claim"]!, c => (string)c!["result"]!);
            Assert.Equal(SodiumClaimRules.CheckFree(product.ToSodiumFacts()).Result.ToString(), conditions["FreeOfSodium"]);
            Assert.Equal(SodiumClaimRules.CheckLow(product.ToSodiumFacts()).Result.ToString(), conditions["LowInSodium"]);

            // 每个规则编号都要有对应的官方原文。
            var cited = report["citations"]!.AsArray().Select(c => (string)c!["rule"]!).ToHashSet();
            Assert.All(new[] { "nutrients", "exemptions", "sodiumClaimConditions", "claimsNotAllowedOnFront", "claimsNotAllowedOnceSymbolIsAdded" }.SelectMany(k => report[k]!.AsArray())
                .SelectMany(r => r!["rules"]!.AsArray()), rule => Assert.Contains((string)rule!, cited));
        }
    }

    [Theory]
    [InlineData("soup-01", "claimsNotAllowedOnceSymbolIsAdded", "claimsNotAllowedOnFront")] // 现在没有标志，补上以后才冲突
    [InlineData("soup-04", "claimsNotAllowedOnFront", "claimsNotAllowedOnceSymbolIsAdded")] // 现在就有钠的标志
    public async Task Claim_conflicts_with_the_current_or_the_missing_symbol(string id, string expected, string other)
    {
        var report = JsonNode.Parse(await CallAsync("check_label_rules", ("productId", id)))!;
        List<string> Claims(string name) => report[name]!.AsArray().Select(c => (string)c!["claim"]!).ToList();

        Assert.Contains("LowInSodium", Claims(expected));
        Assert.DoesNotContain("ReducedInSodium", Claims(expected)); // "reduced in" 是例外
        Assert.DoesNotContain("LowInSodium", Claims(other));
    }

    [Fact]
    public async Task Checks_whether_allergen_sources_are_named()
    {
        // entree-06 只有法语漏写芥末。
        var report = JsonNode.Parse(await CallAsync("check_allergen_sources", ("productId", "entree-06"), ("sources", new[] { "Mustard", "Fish" })))!.AsArray();

        Assert.True((bool)report[0]!["shownInEnglish"]!);
        Assert.False((bool)report[0]!["shownInFrench"]!);
        Assert.Equal("Moutarde", (string)report[0]!["frenchName"]!);
        Assert.Null(report[1]!["shownInEnglish"]); // 鱼要写具体名称，由人判断
    }

    [Fact]
    public async Task Search_returns_quotable_passages_in_the_right_language()
    {
        var results = JsonNode.Parse(await CallAsync("search_regulations", ("query", "faible teneur en sodium"), ("language", "fr"), ("count", 3)))!.AsArray();

        Assert.Equal(3, results.Count);
        Assert.Contains(results, r => ((string)r!["quote"]!).Contains("au plus 140 mg de sodium par quantité de référence"));
        Assert.All(results, r => Assert.Contains("/fr", (string)r!["url"]!));
    }

    [Theory]
    [InlineData("get_product_content", "productId", "../expected/soup-01", "does not exist")]
    [InlineData("check_label_rules", "productId", "soup-99", "does not exist")]
    [InlineData("search_regulations", "query", " ", "query is empty")]
    public async Task Bad_input_gives_a_clear_error(string tool, string name, string value, string message)
    {
        await using var client = await server.ConnectAsync();
        var result = await client.CallToolAsync(tool, new Dictionary<string, object?> { [name] = value });

        Assert.True(result.IsError);
        Assert.Contains(message, Text(result));
    }

    [Fact]
    public async Task Contentful_is_read_once_and_then_cached()
    {
        await CallAsync("list_products");
        var before = server.Contentful.Requests;
        for (var i = 0; i < 10; i++) await CallAsync("list_products");

        Assert.Equal(before, server.Contentful.Requests);
    }

    [Fact]
    public async Task Answers_and_secrets_never_appear_in_a_response()
    {
        foreach (var id in McpServerFixture.Files.Select(f => f.Product.Id))
        {
            var text = await CallAsync("get_product_content", ("productId", id)) + await CallAsync("check_label_rules", ("productId", id));
            Assert.DoesNotContain("secret-delivery-token", text);
            Assert.DoesNotContain("allergenSources", text); // 只在 data/expected 里有的字段
        }
    }

    private async Task<string> CallAsync(string tool, params (string Name, object Value)[] arguments)
    {
        await using var client = await server.ConnectAsync();
        var result = await client.CallToolAsync(tool, arguments.ToDictionary(a => a.Name, a => (object?)a.Value));

        Assert.True(result.IsError is not true, Text(result));
        return Text(result);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static JsonNode ToJson<T>(T value) => JsonSerializer.SerializeToNode(value, ProductFileLoader.Options)!;
}
