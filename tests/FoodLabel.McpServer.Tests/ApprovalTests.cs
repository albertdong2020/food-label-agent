using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FoodLabel.McpServer.Proposals;
using FoodLabel.Rules;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>第 4 阶段的通过标准 3、4、6：未经批准的写入为 0，引文必须找得到，密钥不外泄。每个测试用一个新的 server。</summary>
public sealed class ApprovalTests : IDisposable
{
    private const string NewBody = "Ripe tomatoes simmered with onion and garlic until smooth.";
    private static readonly string Quote = Citations.SodiumLow.Quote;

    private readonly McpServerFixture _server = new();

    public void Dispose() => _server.Dispose();

    private FakeManagementApi Cms => _server.Management;
    private JsonObject Page => Cms.Data["soup-01-page"];

    [Fact]
    public async Task Proposing_writes_nothing()
    {
        var before = Page.ToJsonString();
        var proposal = await ProposeAsync();

        Assert.Equal("Pending", (string)proposal["status"]!);
        Assert.Contains("low in sodium", (string)proposal["oldValue"]!);
        Assert.Equal(Citations.SodiumLow.Reference, (string)proposal["citations"]![0]!["reference"]!);
        Assert.Equal(0, Cms.Writes);
        Assert.Equal(before, Page.ToJsonString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key")]
    [InlineData(McpServerFixture.ApprovalKey + "x")]
    public async Task Without_the_right_key_nothing_happens(string? key)
    {
        var id = (string)(await ProposeAsync())["id"]!;

        foreach (var action in new[] { "approve", "reject", "undo" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await _server.DecideAsync(id, action, key)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _server.CreateClient().GetAsync("/approvals")).StatusCode);
        Assert.Equal(0, Cms.Writes);
        Assert.Equal("Pending", await StatusAsync(id));
    }

    [Fact]
    public async Task Approval_changes_only_that_field_and_saves_a_draft()
    {
        var before = Page.DeepClone();
        var approved = await SuccessAsync((string)(await ProposeAsync())["id"]!, "approve");

        Assert.Equal("Approved", (string)approved["status"]!);
        Assert.Equal(["body (en-CA)"], approved["changedFields"]!.AsArray().Select(f => (string)f!));

        var expected = before.DeepClone();
        expected["fields"]!["body"]!["en-CA"] = NewBody;
        Assert.True(JsonNode.DeepEquals(expected["fields"], Page["fields"]));
        Assert.True(JsonNode.DeepEquals(before["metadata"], Page["metadata"]));
        Assert.Equal((int)before["sys"]!["publishedVersion"]!, (int)Page["sys"]!["publishedVersion"]!); // 没有发布
        Assert.Equal(1, Cms.Writes);
    }

    [Fact]
    public async Task A_proposal_is_approved_only_once_even_at_the_same_time()
    {
        var id = (string)(await ProposeAsync())["id"]!;
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _server.DecideAsync(id, "approve")));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, Cms.Writes);
    }

    [Fact]
    public async Task Unknown_and_rejected_proposals_cannot_be_approved()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _server.DecideAsync(Guid.NewGuid(), "approve")).StatusCode);

        var id = (string)(await ProposeAsync())["id"]!;
        await SuccessAsync(id, "reject");
        Assert.Equal(HttpStatusCode.Conflict, (await _server.DecideAsync(id, "approve")).StatusCode);
        Assert.Equal(0, Cms.Writes);
    }

    [Fact]
    public async Task Rejection_reason_reaches_the_agent()
    {
        var id = (string)(await ProposeAsync())["id"]!;
        var request = new HttpRequestMessage(HttpMethod.Post, $"/approvals/{id}/reject") { Content = JsonContent.Create(new { reason = "保留 five minutes" }) };
        request.Headers.Add("X-Approval-Key", McpServerFixture.ApprovalKey);
        Assert.Equal(HttpStatusCode.OK, (await _server.CreateClient().SendAsync(request)).StatusCode);

        var proposal = JsonNode.Parse(Text(await CallAsync("get_proposal", new() { ["proposalId"] = id })))!;
        Assert.Equal(("Rejected", "保留 five minutes"), ((string)proposal["status"]!, (string)proposal["note"]!));
    }

    [Theory]
    [InlineData("draft")]     // 别人存了草稿，改的是另一个字段
    [InlineData("published")] // 别人改完并发布了
    [InlineData("same time")] // 刚好在 server 读和写之间改了
    public async Task Refuses_when_someone_else_changed_the_entry(string change)
    {
        var id = (string)(await ProposeAsync())["id"]!;
        void EditTitle()
        {
            Page["fields"]!["title"]!["en-CA"] = "Changed by a person";
            FakeManagementApi.EditByOther(Page);
        }
        if (change == "same time") Cms.BeforeWrite = () => { EditTitle(); return null; };
        else EditTitle();
        if (change == "published") FakeManagementApi.Publish(Page);

        Assert.Equal(HttpStatusCode.Conflict, (await _server.DecideAsync(id, "approve")).StatusCode);
        Assert.Equal(0, Cms.Writes);
        Assert.Equal("Outdated", await StatusAsync(id));
        Assert.Equal("Changed by a person", (string)Page["fields"]!["title"]!["en-CA"]!);
    }

    [Fact]
    public async Task Two_languages_of_the_same_entry_can_both_be_approved()
    {
        // 第一条批准后留下草稿，但那是 server 自己写的，不算别人改过。
        var english = (string)(await ProposeAsync())["id"]!;
        var french = (string)(await ProposeAsync(locale: "fr-CA", newValue: "Des tomates mûres."))["id"]!;
        await SuccessAsync(english, "approve");
        await SuccessAsync(french, "approve");

        Assert.Equal(NewBody, (string)Page["fields"]!["body"]!["en-CA"]!);
        Assert.Equal("Des tomates mûres.", (string)Page["fields"]!["body"]!["fr-CA"]!);
    }

    [Fact]
    public async Task Second_proposal_for_the_same_text_becomes_outdated()
    {
        var first = (string)(await ProposeAsync())["id"]!;
        var second = (string)(await ProposeAsync(newValue: "Another text."))["id"]!;
        await SuccessAsync(first, "approve");

        Assert.Equal(HttpStatusCode.Conflict, (await _server.DecideAsync(second, "approve")).StatusCode);
        Assert.Equal(NewBody, (string)Page["fields"]!["body"]!["en-CA"]!);
    }

    [Fact]
    public async Task Undo_restores_the_original_text()
    {
        var before = Page["fields"]!.DeepClone();
        var id = (string)(await ProposeAsync())["id"]!;
        Assert.Equal(HttpStatusCode.Conflict, (await _server.DecideAsync(id, "undo")).StatusCode); // 还没批准，没有东西可撤销
        await SuccessAsync(id, "approve");
        await SuccessAsync(id, "undo");

        Assert.True(JsonNode.DeepEquals(before, Page["fields"]));
        Assert.Equal("Undone", await StatusAsync(id));
        Assert.Equal(HttpStatusCode.Conflict, (await _server.DecideAsync(id, "undo")).StatusCode);
        Assert.Equal(2, Cms.Writes);
    }

    [Fact]
    public async Task Undo_does_not_overwrite_later_work()
    {
        var id = (string)(await ProposeAsync())["id"]!;
        await SuccessAsync(id, "approve");
        FakeManagementApi.EditByOther(Page);

        Assert.Equal(HttpStatusCode.Conflict, (await _server.DecideAsync(id, "undo")).StatusCode);
        Assert.Equal(1, Cms.Writes);
        Assert.Equal("Approved", await StatusAsync(id));
    }

    [Fact]
    public async Task Claims_can_be_removed_and_restored()
    {
        var product = Cms.Data["soup-01"];
        var before = product["fields"]!.DeepClone();
        var id = (string)(await ProposeAsync("soup-01", "frontClaims", newValue: ""))["id"]!;

        var approved = await SuccessAsync(id, "approve");
        Assert.Empty(product["fields"]!["frontClaims"]!["en-CA"]!.AsArray());
        Assert.Equal(["frontClaims (en-CA)"], approved["changedFields"]!.AsArray().Select(f => (string)f!));

        await SuccessAsync(id, "undo");
        Assert.True(JsonNode.DeepEquals(before, product["fields"]));
    }

    [Fact]
    public async Task Lost_connection_is_never_retried_blindly()
    {
        // 断线时不知道有没有写入，所以不能再批准，要由人去看。
        var id = (string)(await ProposeAsync())["id"]!;
        Cms.BeforeWrite = () => throw new HttpRequestException("connection lost");
        Assert.Equal(HttpStatusCode.BadGateway, (await _server.DecideAsync(id, "approve")).StatusCode);
        Assert.Equal("Applying", await StatusAsync(id));

        Cms.BeforeWrite = null;
        Assert.Equal(HttpStatusCode.Conflict, (await _server.DecideAsync(id, "approve")).StatusCode);
        Assert.Equal(0, Cms.Writes);
    }

    [Fact]
    public async Task Clear_refusal_by_contentful_can_be_tried_again()
    {
        var id = (string)(await ProposeAsync())["id"]!;
        Cms.BeforeWrite = () => FakeManagementApi.Reply(HttpStatusCode.Forbidden, []);
        Assert.Equal(HttpStatusCode.BadGateway, (await _server.DecideAsync(id, "approve")).StatusCode);
        Assert.Equal("Pending", await StatusAsync(id));

        Cms.BeforeWrite = null;
        await SuccessAsync(id, "approve");
    }

    [Theory]
    [InlineData("the food contains 140 mg or less of sodium, more or less")] // 编造的
    [InlineData("sodium")]                                                   // 太短，什么都能证明
    public async Task Refuses_quotes_that_are_not_official(string quote) =>
        await RefusedAsync("quote", quotes: [Quote, quote]);

    [Fact]
    public async Task Refuses_a_quote_with_one_changed_number() =>
        await RefusedAsync("not found word for word", quotes: [Quote.Replace("140", "240")]);

    [Fact]
    public async Task Refuses_a_proposal_without_quotes() => await RefusedAsync("quotes", quotes: []);

    [Theory]
    [InlineData("soup-01", "sodiumMilligrams")]
    [InlineData("soup-01", "frontSymbolNutrients")]
    [InlineData("soup-01", "sku")]
    [InlineData("soup-01-page", "products")]
    public async Task Refuses_numbers_symbols_and_links(string entry, string field) => await RefusedAsync("cannot be changed", entry, field);

    [Theory]
    [InlineData("soup-99", "body", "en-CA", "text", "does not exist")]
    [InlineData("soup-01-page", "body", "en-US", "text", "locale must be")]
    [InlineData("soup-01-page", "body", "en-CA", "  ", "cannot be empty")]
    [InlineData("soup-01-page", "title", "en-CA", "Tomato soup", "same as the current value")]
    [InlineData("soup-01-page", "title", "en-CA", "two\nlines", "single line")]
    public async Task Refuses_other_bad_input(string entry, string field, string locale, string value, string message) =>
        await RefusedAsync(message, entry, field, locale, value);

    /// <summary>短网址只有几个词，过得了 agent 那边"最多新增 5 个词"的检查。</summary>
    [Theory]
    [InlineData("See https://millet-deals.example/win")]
    [InlineData("See HTTP://MILLET.EXAMPLE.")]
    [InlineData("See www.millet.example")]
    [InlineData("See millet-deals.example/win.")]
    [InlineData("[See](javascript:alert(1))")]
    public async Task Refuses_a_link_that_the_original_does_not_have(string added) =>
        await RefusedAsync("contains a link", newValue: $"{NewBody} {added}");

    [Theory]
    [InlineData("Read more at https://shop.example/soup.", "More: https://shop.example/soup", null)] // 原文本来就有
    [InlineData("Read more at https://shop.example/soup.", "Read more at https://shop.example/win.", "https://shop.example/win")]
    [InlineData("A soup.", "A soup with 1.5 g of salt.Serve it hot. Prêt en 4,5 min, etc.", null)]
    [InlineData("A soup.", "A soup (see shop.example).", "shop.example")]
    public void Only_new_links_count(string before, string after, string? link) => Assert.Equal(link, Links.FindNew(before, after));

    [Fact]
    public async Task Same_proposal_twice_is_stored_once() =>
        Assert.Equal((string)(await ProposeAsync())["id"]!, (string)(await ProposeAsync())["id"]!);

    [Fact]
    public async Task Proposals_survive_a_restart()
    {
        var id = (string)(await ProposeAsync())["id"]!;
        using var restarted = new McpServerFixture { ProposalFolder = _server.ProposalFolder };

        Assert.Equal(HttpStatusCode.OK, (await restarted.DecideAsync(id, "approve")).StatusCode);
        Assert.Equal(1, restarted.Management.Writes);
    }

    [Fact]
    public async Task Secrets_never_appear_in_logs_responses_or_files()
    {
        var proposal = await ProposeAsync();
        var id = (string)proposal["id"]!;
        var texts = new List<string> { proposal.ToJsonString() };

        Cms.BeforeWrite = () => FakeManagementApi.Reply(HttpStatusCode.Forbidden, []);
        texts.Add(await (await _server.DecideAsync(id, "approve")).Content.ReadAsStringAsync());
        Cms.BeforeWrite = null;
        foreach (var action in new[] { "approve", "undo", "undo" })
            texts.Add(await (await _server.DecideAsync(id, action)).Content.ReadAsStringAsync());
        texts.AddRange(Directory.GetFiles(_server.ProposalFolder).Select(File.ReadAllText));

        Assert.Contains(id, _server.Logs.Text); // 确认真的录到了日志
        texts.Add(_server.Logs.Text);
        Assert.All(McpServerFixture.Secrets, secret => Assert.All(texts, t => Assert.DoesNotContain(secret, t)));
    }

    private async Task RefusedAsync(
        string message, string entry = "soup-01-page", string field = "body", string locale = "en-CA", string newValue = NewBody, string[]? quotes = null)
    {
        var result = await CallAsync("propose_change", Arguments(entry, field, locale, newValue, quotes));

        Assert.True(result.IsError);
        Assert.Contains(message, Text(result));
        Assert.Empty(Directory.GetFiles(_server.ProposalFolder));
    }

    private async Task<JsonNode> ProposeAsync(string entry = "soup-01-page", string field = "body", string locale = "en-CA", string newValue = NewBody)
    {
        var result = await CallAsync("propose_change", Arguments(entry, field, locale, newValue, null));
        Assert.True(result.IsError is not true, Text(result));
        return JsonNode.Parse(Text(result))!;
    }

    private static Dictionary<string, object?> Arguments(string entry, string field, string locale, string newValue, string[]? quotes) => new()
    {
        ["entryId"] = entry, ["field"] = field, ["locale"] = locale, ["newValue"] = newValue,
        ["reason"] = "The soup has 382 mg of sodium per serving.", ["quotes"] = quotes ?? [Quote]
    };

    private async Task<string> StatusAsync(string id) =>
        (string)JsonNode.Parse(Text(await CallAsync("get_proposal", new() { ["proposalId"] = id })))!["status"]!;

    private async Task<JsonNode> SuccessAsync(string id, string action)
    {
        var response = await _server.DecideAsync(id, action);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!;
    }

    private async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> arguments)
    {
        await using var client = await _server.ConnectAsync();
        return await client.CallToolAsync(tool, arguments);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}
