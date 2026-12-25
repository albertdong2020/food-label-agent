using System.Text.Json;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.McpServer.Changes;
using FoodLabel.Retrieval;
using FoodLabel.Rules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>6a 的通过标准，见 docs/decisions.md 第 36 条。</summary>
public class ChangeToolTests(McpServerFixture server) : IClassFixture<McpServerFixture>
{
    // ---- 标准 1、2：变更计算 ----

    [Fact]
    public async Task Sodium_from_120_to_380_needs_a_symbol_and_ends_the_low_sodium_claim()
    {
        var report = await CheckAsync("soup-08", new { sodiumMilligrams = 380, unroundedSodiumMilligrams = 382 });
        string Low(string side) => (string)report[side]!["rules"]!["sodiumClaimConditions"]!.AsArray().Single(c => (string)c!["claim"]! == "LowInSodium")!["result"]!;

        Assert.Empty(report["before"]!["rules"]!["missingFromSymbol"]!.AsArray());
        Assert.Equal("Pass", Low("before"));
        Assert.Equal(["Sodium"], Strings(report["after"]!["rules"]!["missingFromSymbol"]));
        Assert.Equal("Fail", Low("after"));

        var sodium = report["changed"]!.AsArray().Single(c => (string)c!["field"]! == "sodiumMilligrams")!;
        Assert.Equal(("120", "380", 5m, 17m), ((string)sodium["before"]!, (string)sodium["after"]!, (decimal)sodium["percentBefore"]!, (decimal)sodium["percentAfter"]!));
        Assert.Equal(2, report["changed"]!.AsArray().Count);
    }

    [Fact]
    public async Task Before_is_the_same_as_the_existing_tools_for_every_product()
    {
        foreach (var product in McpServerFixture.Files.Select(f => f.Product))
        {
            // 钙加 1 mg：一定算有变化，又不影响取整检查。
            var report = await CheckAsync(product.Id, new { calciumMilligrams = product.CalciumMilligrams + 1 });

            Assert.True(JsonNode.DeepEquals(await CallAsync("check_label_rules", new { productId = product.Id }), report["before"]!["rules"]), product.Id);
            Assert.True(JsonNode.DeepEquals(
                await CallAsync("check_allergen_sources", new { productId = product.Id, sources = Enum.GetNames<AllergenSource>() }), report["before"]!["allergens"]), product.Id);
            Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(product, ProductFileLoader.Options), report["before"]!["product"]), product.Id);
        }
    }

    [Fact]
    public async Task New_ingredients_are_checked_against_the_unchanged_allergen_statement()
    {
        // soup-01 只声明了小麦。配料里写 "milk" 就算写明；只写 whey 不算。
        async Task<bool?> Shown(string english, string french)
        {
            var report = await CheckAsync("soup-01", new { ingredients = new Dictionary<string, string> { ["en-CA"] = english, ["fr-CA"] = french } });
            Assert.Equal(["ingredients.en-CA", "ingredients.fr-CA"], report["changed"]!.AsArray().Select(c => (string)c!["field"]!));
            return (bool?)report["after"]!["allergens"]!.AsArray().Single(a => (string)a!["source"]! == "Milk")!["shownInEnglish"];
        }

        Assert.False(await Shown("Water, Tomato paste, Whey powder", "Eau, Pâte de tomates, Poudre de lactosérum"));
        Assert.True(await Shown("Water, Tomato paste, Whey powder (milk)", "Eau, Pâte de tomates, Poudre de lactosérum (lait)"));
    }

    [Fact]
    public async Task Added_sugar_ends_the_yogurt_exemption()
    {
        // yogurt-08 的糖 15 g 达到门槛，靠豁免才不用标志。
        var report = await CheckAsync("yogurt-08", new
        {
            ingredients = new Dictionary<string, string> { ["en-CA"] = "Milk, Cream, Mangoes, Sugars (sugar), Bacterial cultures", ["fr-CA"] = "Lait, Crème, Mangues, Sucres (sucre), Cultures bactériennes" }
        });

        Assert.DoesNotContain("Sugars", Strings(report["before"]!["rules"]!["missingFromSymbol"]));
        Assert.Contains("Sugars", Strings(report["after"]!["rules"]!["missingFromSymbol"]));
    }

    [Theory]
    [InlineData(300, 298, new[] { "Sodium" })] // 13%，低于 15%
    [InlineData(340, 342, new string[0])]      // 15%，正好还在门槛上
    public async Task A_symbol_that_is_no_longer_required_is_left_to_a_person(int sodium, int unrounded, string[] expected)
    {
        // soup-04 现在有钠的标志。
        var report = await CheckAsync("soup-04", new { sodiumMilligrams = sodium, unroundedSodiumMilligrams = unrounded });
        Assert.Equal(expected, Strings(report["symbolNoLongerRequired"]));
    }

    // ---- 标准 3：不合格的变更 ----

    [Theory]
    [InlineData("""{ }""", "Nothing changes")]
    [InlineData("""{ "sodiumMilligrams": 120, "unroundedSodiumMilligrams": 118 }""", "Nothing changes")]
    [InlineData("""{ "sodiumMilligrams": 380 }""", "Give both sodium values")]
    [InlineData("""{ "sodiumMilligrams": 382, "unroundedSodiumMilligrams": 382 }""", "rounds to 380 mg")]
    [InlineData("""{ "sugarsGrams": 6.5 }""", "sugarsGrams must be the rounded label value")]
    [InlineData("""{ "saturatedFatGrams": 1.2 }""", "saturatedFatGrams must be the rounded label value")]
    [InlineData("""{ "calciumMilligrams": -1 }""", "cannot be negative")]
    [InlineData("""{ "ingredients": { "en-CA": "Water", "fr-CA": " " } }""", "both English and French")]
    public async Task Bad_changes_are_refused_with_a_reason(string change, string reason)
    {
        var result = await RawAsync("check_change", new() { ["productId"] = "soup-08", ["change"] = JsonNode.Parse(change) });

        Assert.True(result.IsError);
        Assert.Contains(reason, Text(result));
    }

    [Theory]
    [InlineData("""{ "servingSizeValue": 200 }""")]
    [InlineData("""{ "frontClaims": { "en-CA": [], "fr-CA": [] } }""")]
    [InlineData("""{ "ingredients": { "en-CA": "Water" } }""")]
    public async Task Fields_that_cannot_change_are_refused_not_ignored(string change) =>
        Assert.True((await RawAsync("check_change", new() { ["productId"] = "soup-08", ["change"] = JsonNode.Parse(change) })).IsError);

    // ---- 标准 4：没有关联的提及 ----

    [Theory]
    [InlineData("Pour it over leftover GARDEN vegetables.", "-", "en-CA: garden")]                       // 名称里的一个词
    [InlineData("-", "Servez avec notre soupe aux légumes.", "fr-CA: legume")]                           // 只有法语提到
    [InlineData("All our soups are low in sodium.", "-", "en-CA: soup")]                                 // 只写类别
    [InlineData("-", "Tous nos potages ont une faible teneur en sodium.", "fr-CA: potage")]              // 类别的另一个说法
    [InlineData("Every Fernhollow product is low in sodium.", "-", "en-CA: product")]                    // 所有产品
    public void Unlinked_mentions_are_listed(string english, string french, string term)
    {
        var candidate = Assert.Single(Mentions(english, french));

        Assert.Equal("bar-01-promo", candidate.Entry);
        Assert.Contains(term, candidate.Terms);
        Assert.Equal(4, candidate.Texts.Count); // 两个字段，两种语言都给
    }

    [Fact]
    public void Text_without_any_of_the_words_is_not_listed() => Assert.Empty(Mentions("Oats and honey.", "De l’avoine et du miel."));

    [Fact]
    public async Task Linked_entries_are_never_candidates_and_every_exact_name_is()
    {
        foreach (var file in McpServerFixture.Files)
        {
            var found = (await CallAsync("find_mentions", new { productId = file.Product.Id })).AsArray().Select(c => (string)c!["entry"]!).ToHashSet();
            foreach (var other in McpServerFixture.Files)
            {
                foreach (var page in other.Pages) Check(page.Id, page.Products.Contains(file.Product.Id), page.Title, page.Body);
                foreach (var promo in other.Promos) Check(promo.Id, promo.Product == file.Product.Id, promo.Headline, promo.Body);
            }

            void Check(string id, bool linked, params Localized<string>[] texts)
            {
                if (linked) Assert.DoesNotContain(id, found);
                else if (texts.Any(t => t.English.Contains(file.Product.Name.English, StringComparison.OrdinalIgnoreCase)
                    || t.French.Contains(file.Product.Name.French, StringComparison.OrdinalIgnoreCase))) Assert.Contains(id, found);
            }
        }
    }

    // ---- 标准 5：从本机文件读 ----

    [Fact]
    public async Task Files_and_Contentful_give_the_same_results_and_files_refuse_proposals()
    {
        // 覆盖一项设置，其他都和平常的 server 一样。
        await using var factory = server.WithWebHostBuilder(b => b.UseSetting("Content:Folder", "data/products"));
        var requests = server.Contentful.Requests;
        await using var files = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp") }, factory.CreateClient(), ownsHttpClient: true));
        async Task<CallToolResult> FromFiles(string tool, Dictionary<string, object?> arguments) => await files.CallToolAsync(tool, arguments);

        Assert.Equal(Text(await RawAsync("list_products", [])), Text(await FromFiles("list_products", [])));
        foreach (var id in McpServerFixture.Files.Select(f => f.Product.Id))
            foreach (var tool in new[] { "get_product_content", "check_label_rules", "find_mentions" })
                Assert.Equal(Text(await RawAsync(tool, new() { ["productId"] = id })), Text(await FromFiles(tool, new() { ["productId"] = id })));

        var refused = await FromFiles("propose_change", new()
        {
            ["entryId"] = "soup-01-page", ["field"] = "body", ["locale"] = "en-CA", ["newValue"] = "New text.", ["reason"] = "Test", ["quotes"] = new[] { Citations.SodiumLow.Quote }
        });
        Assert.True(refused.IsError);
        Assert.Contains("does not exist", Text(refused));
    }

    // ---- 标准 6：官方编号和日期 ----

    [Fact]
    public async Task Source_versions_are_the_official_ones()
    {
        async Task<string> Summary(string reference) => (string)(await CallAsync("get_source_versions", new { references = new[] { reference } }))[0]!["summary"]!;

        // 期望值是人工从 docs/sources 的网页抄来的。
        Assert.Equal("Food and Drug Regulations, C.R.C., c. 870; last amended 2026-10-01; current to 2026-12-07; section history SOR/2022-168, s. 13 / SOR/2022-169, s. 13 / SOR/2024-244, s. 17",
            await Summary("FDR B.01.350(1)(b)"));
        Assert.Equal("Front-of-package nutrition symbol labelling guide for industry, Version 2; published May 2023; page modified 2025-09-03", await Summary("FOP guide, 4.2"));
        Assert.Equal("Table of Daily Values; published 20 October, 2022", await Summary("Table of Daily Values, Part 1, item 6, column 3"));
        Assert.Equal("Table of Reference Amounts for Food; published October 18, 2024; supersedes November 24, 2022", await Summary("Reference amounts, item T.1"));
        Assert.Equal("Table of Permitted Nutrient Content Statements and Claims; page modified 2025-09-02", await Summary("Claims table, item 32"));
    }

    [Fact]
    public void Every_citation_and_every_passage_has_a_version()
    {
        var folder = Path.Combine(McpServerFixture.Root, "docs", "sources", "2026-12-24");
        var versions = new SourceVersions(folder);

        Assert.All(Citations.All(), c =>
        {
            var version = versions.Find(c.Reference);
            Assert.True(version is { Number: not null } or { Published: not null } or { PageModified: not null }, c.Reference);
            if (c.Reference.StartsWith("FDR ")) Assert.True(version!.Amendments.Count > 0, c.Reference);
        });
        Assert.All(PassageBuilder.LoadFolder(folder, 1200).Select(p => p.Reference).Distinct(), r => Assert.NotNull(versions.Find(r)));
    }

    [Fact]
    public async Task Proposals_show_the_official_version()
    {
        var proposal = await CallAsync("propose_change", new
        {
            entryId = "soup-01-page", field = "body", locale = "en-CA", newValue = "Ripe tomatoes.", reason = "Test", quotes = new[] { Citations.ClaimSymbolConflict.Quote }
        });
        Assert.StartsWith("Food and Drug Regulations, C.R.C., c. 870; last amended 2026-10-01", (string)proposal["citations"]![0]!["version"]!);
    }

    // ---- 共用 ----

    private static IReadOnlyList<MentionCandidate> Mentions(string english, string french)
    {
        var soup = McpServerFixture.Files.Single(f => f.Product.Id == "soup-08").Product; // Garden vegetable soup / Soupe aux légumes du jardin
        var promo = new PromoCopy("bar-01-promo", "bar-01", "store", new("-", "-"), new(english, french));
        return MentionFinder.Find(new ProductCatalog([soup], [], [promo], new Dictionary<string, PublishedEntry>()), soup);
    }

    private Task<JsonNode> CheckAsync(string productId, object change) => CallAsync("check_change", new { productId, change });

    private async Task<JsonNode> CallAsync(string tool, object arguments)
    {
        var result = await RawAsync(tool, JsonSerializer.SerializeToNode(arguments)!.AsObject().ToDictionary(a => a.Key, a => (object?)a.Value));
        Assert.True(result.IsError is not true, Text(result));
        return JsonNode.Parse(Text(result))!;
    }

    private async Task<CallToolResult> RawAsync(string tool, Dictionary<string, object?> arguments)
    {
        await using var client = await server.ConnectAsync();
        return await client.CallToolAsync(tool, arguments);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static List<string> Strings(JsonNode? list) => list!.AsArray().Select(v => (string)v!).ToList();
}
