using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>
/// 流程 B 的样本，给 Python 的测试用。做法和 AgentFixtureTests 相同：UPDATE_FIXTURES=1 时更新。
/// 只收调整组和 soup-08；验证组不能出现在 agent 的测试里。
/// </summary>
public class ChangeFixtureTests(McpServerFixture server) : IClassFixture<McpServerFixture>
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public async Task Tuning_cases_match_the_server()
    {
        var folder = Path.Combine(McpServerFixture.Root, "data", "changes", "tuning");
        await using var factory = server.WithWebHostBuilder(b => b.UseSetting("Content:Folder", Path.Combine(folder, "products")));
        await using var client = await ConnectAsync(factory.CreateClient());

        foreach (var path in Directory.GetFiles(Path.Combine(folder, "cases"), "*.json").Order(StringComparer.Ordinal))
            await CompareAsync(client, JsonNode.Parse(await File.ReadAllTextAsync(path))!);
    }

    [Fact]
    public async Task Soup_08_matches_the_server()
    {
        await using var client = await ConnectAsync(server.CreateClient());
        await CompareAsync(client, JsonNode.Parse("""
            { "id": "soup-08-sodium", "product": "soup-08", "reason": "换了汤底", "changes": { "sodiumMilligrams": 380, "unroundedSodiumMilligrams": 382 } }
            """)!);
    }

    private static async Task CompareAsync(McpClient client, JsonNode change)
    {
        var product = (string)change["product"]!;
        async Task<JsonNode> Call(string tool, Dictionary<string, object?> arguments)
        {
            var result = await client.CallToolAsync(tool, arguments);
            var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
            Assert.True(result.IsError is not true, text);
            return JsonNode.Parse(text)!;
        }

        var actual = new JsonObject
        {
            ["change"] = change.DeepClone(),
            ["get_product_content"] = await Call("get_product_content", new() { ["productId"] = product }),
            ["check_change"] = await Call("check_change", new() { ["productId"] = product, ["change"] = change["changes"] }),
            ["find_mentions"] = await Call("find_mentions", new() { ["productId"] = product })
        };

        var path = Path.Combine(McpServerFixture.Root, "agent", "tests", "fixtures", "changes", $"{(string)change["id"]!}.json");
        if (Environment.GetEnvironmentVariable("UPDATE_FIXTURES") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual.ToJsonString(Options) + "\n");
        }
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(await File.ReadAllTextAsync(path)), actual), $"{path} 过期了，设 UPDATE_FIXTURES=1 再跑一次");
    }

    private static async Task<McpClient> ConnectAsync(HttpClient http) => await McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp") }, http, ownsHttpClient: true));
}
