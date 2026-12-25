using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoodLabel.Rules;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>
/// Python 的测试不启动 server，用的是 agent/tests/fixtures 里存好的返回内容。
/// 这个测试保证它们和真正的 server 一致。server 改了以后，设环境变量 UPDATE_FIXTURES=1 再跑一次来更新。
/// </summary>
public class AgentFixtureTests(McpServerFixture server) : IClassFixture<McpServerFixture>
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Theory]
    [InlineData("soup-01")]
    [InlineData("soup-02")]
    [InlineData("soup-04")]
    [InlineData("soup-05")]
    [InlineData("bar-01")]
    [InlineData("bar-06")]
    [InlineData("entree-06")]
    public async Task Fixtures_match_the_server(string id)
    {
        await using var client = await server.ConnectAsync();
        async Task<JsonNode> Call(string tool, Dictionary<string, object?> arguments) =>
            JsonNode.Parse(string.Concat((await client.CallToolAsync(tool, arguments)).Content.OfType<TextContentBlock>().Select(c => c.Text)))!;

        var actual = new JsonObject
        {
            ["get_product_content"] = await Call("get_product_content", new() { ["productId"] = id }),
            ["check_label_rules"] = await Call("check_label_rules", new() { ["productId"] = id }),
            ["check_allergen_sources"] = await Call("check_allergen_sources", new() { ["productId"] = id, ["sources"] = Enum.GetNames<AllergenSource>() })
        };

        var path = Path.Combine(McpServerFixture.Root, "agent", "tests", "fixtures", $"{id}.json");
        if (Environment.GetEnvironmentVariable("UPDATE_FIXTURES") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual.ToJsonString(Options) + "\n");
        }
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(await File.ReadAllTextAsync(path)), actual), $"{id} 的样本过期了，设 UPDATE_FIXTURES=1 再跑一次");
    }
}
