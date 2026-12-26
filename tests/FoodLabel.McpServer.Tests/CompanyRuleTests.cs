using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FoodLabel.McpServer.Proposals;
using FoodLabel.Rules;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>6d 的通过标准 1、2，见 docs/decisions.md 第 39 条。每个测试用一个新的 server。</summary>
public sealed class CompanyRuleTests : IDisposable
{
    private const string Reason = "这里不对。法语文案用 vous，不用 tu。";

    private readonly McpServerFixture _server = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task A_suggestion_has_no_effect_until_a_person_confirms_it()
    {
        var rule = await SuggestAsync(await RejectedAsync());
        Assert.Equal(("Pending", Reason), ((string)rule["status"]!, (string)rule["note"]!));
        Assert.Empty(await RulesAsync());

        await DecideAsync(rule, "approve", HttpStatusCode.OK);
        var approved = Assert.Single(await RulesAsync())!;
        Assert.Equal(("French", "法语文案用 vous，不用 tu"), ((string)approved["language"]!, (string)approved["text"]!));
        Assert.Null(approved["note"]); // agent 只看到规定本身

        await DecideAsync(rule, "disable", HttpStatusCode.OK);
        Assert.Empty(await RulesAsync());
        Assert.Equal(0, _server.Management.Writes);
    }

    [Fact]
    public async Task Rejected_rules_are_not_used_and_not_asked_again()
    {
        var proposal = await RejectedAsync();
        var rule = await SuggestAsync(proposal);
        await DecideAsync(rule, "reject", HttpStatusCode.OK);

        Assert.Empty(await RulesAsync());
        Assert.Equal("Rejected", (string)(await SuggestAsync(proposal))["status"]!); // 还是原来那条，不会再问人
        await DecideAsync(rule, "approve", HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key")]
    [InlineData(McpServerFixture.ApprovalKey + "x")]
    public async Task Without_the_right_key_nothing_happens(string? key)
    {
        var rule = await SuggestAsync(await RejectedAsync());

        foreach (var action in new[] { "approve", "reject", "disable" }) await DecideAsync(rule, action, HttpStatusCode.Unauthorized, key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Post, "/company-rules", key, new { language = "French", text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/company-rules", key)).StatusCode);
        Assert.Empty(await RulesAsync());
    }

    [Theory]
    [InlineData("missing", "法语文案用 vous")]    // 没有这条建议
    [InlineData("pending", "法语文案用 vous")]    // 还没有处理
    [InlineData("approved", "法语文案用 vous")]   // 批准了，不是拒绝
    [InlineData("no reason", "法语文案用 vous")]  // 拒绝了，但没写原因
    [InlineData("rejected", "英语文案用 you")]    // 原话对不上
    [InlineData("rejected", "Ripe tomatoes")]     // 来自产品文字，不是拒绝原因
    [InlineData("rejected", "用")]                // 太短，什么都能证明
    public async Task Only_the_words_of_a_person_can_become_a_rule(string source, string quote)
    {
        var id = source switch
        {
            "missing" => Guid.NewGuid().ToString(),
            "rejected" => await RejectedAsync(),
            _ => await ProposeAsync()
        };
        if (source == "approved") Assert.Equal(HttpStatusCode.OK, (await _server.DecideAsync(id, "approve")).StatusCode);
        if (source == "no reason") Assert.Equal(HttpStatusCode.OK, (await _server.DecideAsync(id, "reject")).StatusCode);

        Assert.True((await SuggestRawAsync(id, quote: quote)).IsError);
        Assert.Empty(JsonNode.Parse(await (await SendAsync(HttpMethod.Get, "/company-rules")).Content.ReadAsStringAsync())!.AsArray());
    }

    [Theory]
    [InlineData("", "French")]
    [InlineData("two\nlines", "French")]
    [InlineData("法语文案用 vous", "German")]
    [InlineData("201", "French")]
    public async Task Bad_rules_are_refused(string text, string language)
    {
        if (text == "201") text = new string('x', 201);
        Assert.True((await SuggestRawAsync(await RejectedAsync(), text: text, language: language)).IsError);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/company-rules", body: new { language, text })).StatusCode);
        Assert.Empty(await RulesAsync());
    }

    [Fact]
    public async Task At_most_twenty_rules_are_active()
    {
        for (var i = 1; i <= 20; i++) Assert.Equal(HttpStatusCode.OK, (await AddAsync($"Rule {i}")).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await AddAsync("Rule 21")).StatusCode);
        var suggested = await SuggestAsync(await RejectedAsync());
        await DecideAsync(suggested, "approve", HttpStatusCode.Conflict);
        Assert.Equal(20, (await RulesAsync()).Count);

        await DecideAsync((await RulesAsync())[0]!, "disable", HttpStatusCode.OK);
        await DecideAsync(suggested, "approve", HttpStatusCode.OK);
    }

    [Fact]
    public async Task Rules_survive_a_restart_and_do_not_mix_with_proposals()
    {
        await AddAsync("英语文案写 tray，不写 box");
        await RejectedAsync();
        using var restarted = new McpServerFixture { ProposalFolder = _server.ProposalFolder };
        await using var client = await restarted.ConnectAsync();

        Assert.Contains("tray", Text(await client.CallToolAsync("get_company_rules")));
        Assert.Single(restarted.Services.GetService(typeof(MainWorkspace)) is MainWorkspace main ? main.Workspace.Proposals.All : []);
    }

    // ---- 共用 ----

    private async Task<string> ProposeAsync()
    {
        var result = await CallAsync("propose_change", new()
        {
            ["entryId"] = "soup-01-page", ["field"] = "body", ["locale"] = "fr-CA", ["newValue"] = "Des tomates mûres.", ["reason"] = "Test", ["quotes"] = new[] { Citations.SodiumLow.Quote }
        });
        return (string)JsonNode.Parse(Text(result))!["id"]!;
    }

    private async Task<string> RejectedAsync()
    {
        var id = await ProposeAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/approvals/{id}/reject", body: new { reason = Reason })).StatusCode);
        return id;
    }

    private async Task<JsonNode> SuggestAsync(string proposalId)
    {
        var result = await SuggestRawAsync(proposalId);
        Assert.True(result.IsError is not true, Text(result));
        return JsonNode.Parse(Text(result))!;
    }

    private Task<CallToolResult> SuggestRawAsync(string proposalId, string quote = "法语文案用 vous，不用 tu", string text = "法语文案用 vous，不用 tu", string language = "French") =>
        CallAsync("propose_company_rule", new() { ["proposalId"] = proposalId, ["quote"] = quote, ["language"] = language, ["text"] = text });

    private async Task<JsonArray> RulesAsync() => JsonNode.Parse(Text(await CallAsync("get_company_rules", [])))!.AsArray();

    private Task<HttpResponseMessage> AddAsync(string text) => SendAsync(HttpMethod.Post, "/company-rules", body: new { language = "Both", text });

    private async Task DecideAsync(JsonNode rule, string action, HttpStatusCode expected, string? key = McpServerFixture.ApprovalKey) =>
        Assert.Equal(expected, (await SendAsync(HttpMethod.Post, $"/company-rules/{(string)rule["id"]!}/{action}", key)).StatusCode);

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? key = McpServerFixture.ApprovalKey, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (key is not null) request.Headers.Add(ApprovalEndpoints.KeyHeader, key);
        return _server.CreateClient().SendAsync(request);
    }

    private async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> arguments)
    {
        await using var client = await _server.ConnectAsync();
        return await client.CallToolAsync(tool, arguments);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}
