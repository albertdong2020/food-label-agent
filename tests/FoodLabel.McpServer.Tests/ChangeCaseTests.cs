using System.Text.Json.Nodes;
using FoodLabel.McpServer.Changes;

namespace FoodLabel.McpServer.Tests;

/// <summary>data/changes 的题目能不能做：答案里没有关联的条目，代码都要能列为候选。标准见 docs/decisions.md 第 37 条。</summary>
public class ChangeCaseTests
{
    [Theory]
    [InlineData("tuning", 3)]
    [InlineData("validation", 10)]
    public async Task Every_unlinked_place_in_the_answers_is_a_candidate(string group, int expectedEntries)
    {
        var folder = Path.Combine(McpServerFixture.Root, "data", "changes", group);
        var catalog = await new FileProductStore(Path.Combine(folder, "products")).GetCatalogAsync(CancellationToken.None);
        var checkedEntries = 0;

        foreach (var path in Directory.GetFiles(Path.Combine(folder, "expected"), "*.json"))
        {
            var answer = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
            var product = catalog.Products.Single(p => p.Id == (string)answer["product"]!);
            var linked = catalog.Pages.Where(p => p.Products.Contains(product.Id)).Select(p => p.Id)
                .Concat(catalog.Promos.Where(p => p.Product == product.Id).Select(p => p.Id)).Append(product.Id).ToHashSet();
            var candidates = MentionFinder.Find(catalog, product).Select(c => c.Entry).ToHashSet();

            foreach (var entry in answer["affected"]!.AsArray().SelectMany(e => e!["locations"]!.AsArray()).Select(l => (string)l!["entry"]!).Distinct().Where(e => !linked.Contains(e)))
            {
                Assert.Contains(entry, candidates);
                checkedEntries++;
            }
        }
        Assert.Equal(expectedEntries, checkedEntries);
    }
}
