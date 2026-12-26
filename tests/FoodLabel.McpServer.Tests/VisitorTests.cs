using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Visitors;
using FoodLabel.Rules;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>第 7 阶段的通过标准 7、8：没有凭证不能批准；访客之间互相看不到，也碰不到 Contentful。每个测试用一个新的 server。</summary>
public sealed class VisitorTests : IDisposable
{
    private const string Site = "https://localhost";
    private const string NewBody = "Ripe tomatoes simmered with onion and garlic until smooth.";

    private readonly McpServerFixture _server = new();

    public void Dispose() => _server.Dispose();

    /// <summary>一位访客的浏览器。Id 是 agent 知道的编号，浏览器自己并不需要。</summary>
    private sealed record Browser(string Cookie, string Csrf)
    {
        public string Id => Cookie.Split('=')[1].Split('.')[0];
    }

    // ---- 标准 8：互相看不到，也碰不到 Contentful ----

    [Fact]
    public async Task Approval_changes_only_the_copy_of_that_visitor()
    {
        var (anna, ben) = (await StartAsync(), await StartAsync());
        var id = await ProposeAsync(anna);

        var approved = await SuccessAsync(anna, id, "approve");
        Assert.Equal(("Approved", "body (en-CA)"), ((string)approved["status"]!, (string)Assert.Single(approved["changedFields"]!.AsArray())!));

        Assert.Empty(await ProposalsAsync(ben));
        Assert.Contains("does not exist", await ToolErrorAsync(ben.Id, "get_proposal", new() { ["proposalId"] = id }));
        foreach (var action in new[] { "approve", "reject", "undo" })
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(ben, HttpMethod.Post, $"/api/proposals/{id}/{action}")).StatusCode);

        // 两位访客改同一个字段，不会互相挡住。
        await SuccessAsync(ben, await ProposeAsync(ben), "approve");

        Assert.Equal("Undone", (string)(await SuccessAsync(anna, id, "undo"))["status"]!);
        Assert.Equal("Approved", (string)Assert.Single(await ProposalsAsync(ben))!["status"]!);
        AssertRealDataUntouched();
    }

    [Fact]
    public async Task Two_changes_to_one_entry_are_both_kept_and_can_be_undone()
    {
        var anna = await StartAsync();
        var (body, title) = (await ProposeAsync(anna), await ProposeAsync(anna, "title", "Smooth tomato soup"));
        await SuccessAsync(anna, body, "approve");
        await SuccessAsync(anna, title, "approve");

        // 和 Contentful 相同：后来又写过，就只能先撤销后面那一条。
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(anna, HttpMethod.Post, $"/api/proposals/{title}/undo")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(anna, HttpMethod.Post, $"/api/proposals/{body}/undo")).StatusCode);
        AssertRealDataUntouched();
    }

    [Fact]
    public async Task Tools_still_return_the_published_text_after_an_approval()
    {
        var anna = await StartAsync();
        await SuccessAsync(anna, await ProposeAsync(anna), "approve");
        Assert.Contains("Our tomato soup is low in sodium", Text(await CallAsync(anna.Id, "get_product_content", new() { ["productId"] = "soup-01" })));
    }

    [Fact]
    public async Task Rules_from_a_rejection_stay_with_that_visitor()
    {
        var anna = await StartAsync();
        var id = await ProposeAsync(anna);
        const string reason = "French copy says potage, not soupe";
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(anna, HttpMethod.Post, $"/api/proposals/{id}/reject", new { reason })).StatusCode);

        Dictionary<string, object?> rule = new() { ["proposalId"] = id, ["quote"] = reason, ["language"] = "French", ["text"] = reason };
        Assert.Contains("rejected with a reason", await ToolErrorAsync((await StartAsync()).Id, "propose_company_rule", rule));
        Assert.Contains("rejected with a reason", await ToolErrorAsync(null, "propose_company_rule", rule));
        Assert.Equal("Pending", (string)JsonNode.Parse(Text(await CallAsync(anna.Id, "propose_company_rule", rule)))!["status"]!);
        AssertRealDataUntouched();
    }

    // 空的编号在下面用真正的 Kestrel 测，因为内存里的 server 收不到空的请求头。
    [Theory]
    [InlineData("not-an-id")]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    public async Task A_wrong_visitor_id_never_falls_back_to_the_real_workspace(string id)
    {
        Assert.Contains("does not exist or has expired", await ToolErrorAsync(id, "propose_change", Arguments()));
        Assert.Contains("does not exist or has expired", await ToolErrorAsync(id, "get_company_rules", []));
        AssertRealDataUntouched();
    }

    [Fact]
    public async Task Everything_is_gone_after_two_hours()
    {
        var anna = await StartAsync();
        var id = await ProposeAsync(anna);
        _server.Time.Ahead = VisitorRegistry.Lifetime - TimeSpan.FromMinutes(1);
        Assert.Single(await ProposalsAsync(anna));

        _server.Time.Ahead = VisitorRegistry.Lifetime + TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(anna, HttpMethod.Post, $"/api/proposals/{id}/approve")).StatusCode);
        Assert.Contains("has expired", await ToolErrorAsync(anna.Id, "get_proposal", new() { ["proposalId"] = id }));

        var visitors = _server.Services.GetRequiredService<VisitorRegistry>();
        visitors.RemoveExpired();
        Assert.Equal(0, visitors.Count);
    }

    // ---- 标准 7：没有凭证不能批准 ----

    [Fact]
    public async Task Nothing_happens_without_the_right_credential()
    {
        var (anna, ben) = (await StartAsync(), await StartAsync());
        var id = await ProposeAsync(anna);
        var secret = ben.Cookie.Split('.')[1];

        (string Name, HttpStatusCode Expected, string? Cookie, string? Csrf, string? Origin)[] attacks =
        [
            ("no cookie", HttpStatusCode.Unauthorized, null, anna.Csrf, Site),
            ("only the id, which the agent knows", HttpStatusCode.Unauthorized, $"{VisitorEndpoints.CookieName}={anna.Id}", anna.Csrf, Site),
            ("empty secret", HttpStatusCode.Unauthorized, $"{VisitorEndpoints.CookieName}={anna.Id}.", anna.Csrf, Site),
            ("secret of someone else", HttpStatusCode.Unauthorized, $"{VisitorEndpoints.CookieName}={anna.Id}.{secret}", anna.Csrf, Site),
            ("cookie of someone else", HttpStatusCode.Forbidden, ben.Cookie, anna.Csrf, Site),
            ("no csrf token", HttpStatusCode.Forbidden, anna.Cookie, null, Site),
            ("csrf token of someone else", HttpStatusCode.Forbidden, anna.Cookie, ben.Csrf, Site),
            ("other site", HttpStatusCode.Forbidden, anna.Cookie, anna.Csrf, "https://evil.example"),
            ("site with a similar name", HttpStatusCode.Forbidden, anna.Cookie, anna.Csrf, "https://localhost.evil.example"),
            ("other port", HttpStatusCode.Forbidden, anna.Cookie, anna.Csrf, "https://localhost:8443"),
            ("opaque origin", HttpStatusCode.Forbidden, anna.Cookie, anna.Csrf, "null"),
            ("no origin", HttpStatusCode.Forbidden, anna.Cookie, anna.Csrf, null)
        ];
        foreach (var (name, expected, cookie, csrf, origin) in attacks)
            foreach (var action in new[] { "approve", "reject", "undo" })
            {
                var status = (await SendAsync(HttpMethod.Post, $"/api/proposals/{id}/{action}", cookie, csrf, origin)).StatusCode;
                Assert.True(expected == status, $"{name}, {action}: {status}");
            }

        Assert.Equal("Pending", (string)Assert.Single(await ProposalsAsync(anna))!["status"]!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/proposals", null, null, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/visitor", null, null, "https://evil.example")).StatusCode);
        AssertRealDataUntouched();
    }

    [Fact]
    public async Task A_visitor_cannot_decide_about_a_real_proposal()
    {
        var real = (string)JsonNode.Parse(Text(await CallAsync(null, "propose_change", Arguments())))!["id"]!;
        var anna = await StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(anna, HttpMethod.Post, $"/api/proposals/{real}/approve")).StatusCode);
        Assert.Empty(await ProposalsAsync(anna));
        Assert.Equal(0, _server.Management.Writes);
    }

    [Fact]
    public async Task The_cookie_is_protected_and_the_secret_goes_nowhere_else()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/visitor", null, null, Site);
        var header = Assert.Single(response.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        Assert.All(["httponly", "secure", "samesite=strict", "path=/", "max-age=7200"], part => Assert.Contains(part, header));
        Assert.DoesNotContain("domain", header);

        var anna = await ToBrowserAsync(response);
        var secret = anna.Cookie.Split('.')[1];
        var id = await ProposeAsync(anna);
        string[] texts =
        [
            await response.Content.ReadAsStringAsync(),
            Text(await CallAsync(anna.Id, "get_proposal", new() { ["proposalId"] = id })),
            (await SuccessAsync(anna, id, "approve")).ToJsonString(),
            _server.Logs.Text
        ];
        Assert.Contains(id, _server.Logs.Text); // 确认真的录到了日志
        Assert.All(texts, t => Assert.DoesNotContain(secret, t));
    }

    [Fact]
    public async Task Reloading_the_page_keeps_the_same_visitor()
    {
        var anna = await StartAsync();
        var id = await ProposeAsync(anna);
        var again = await SendAsync(HttpMethod.Post, "/api/visitor", anna.Cookie, null, Site);
        Assert.False(again.Headers.Contains("Set-Cookie"));
        Assert.Equal(anna.Csrf, (string)(await JsonAsync(again))["csrfToken"]!);
        Assert.Equal(id, (string)Assert.Single(await ProposalsAsync(anna))!["id"]!);
    }

    [Fact]
    public async Task Long_reasons_are_refused()
    {
        var anna = await StartAsync();
        var id = await ProposeAsync(anna);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(anna, HttpMethod.Post, $"/api/proposals/{id}/reject", new { reason = new string('x', 301) })).StatusCode);
        Assert.Equal("Pending", (string)Assert.Single(await ProposalsAsync(anna))!["status"]!);
    }

    [Fact]
    public void Visitors_are_limited_and_old_ones_make_room()
    {
        var visitors = _server.Services.GetRequiredService<VisitorRegistry>();
        for (var i = 0; i < VisitorRegistry.MaxVisitors; i++) Assert.NotNull(visitors.Create());
        Assert.Null(visitors.Create());
        _server.Time.Ahead = VisitorRegistry.Lifetime;
        Assert.NotNull(visitors.Create());
    }

    // ---- 线上的设置：真的打开两个端口 ----

    [Fact]
    public async Task On_the_public_site_only_the_visitor_api_can_be_reached()
    {
        var (port, mcpPort) = (FreePort(), FreePort());
        using var server = new McpServerFixture { PublicPorts = (port, mcpPort) };
        server.UseKestrel();
        server.StartServer();
        using var http = new HttpClient();
        var (site, inside) = ($"http://localhost:{port}", $"http://localhost:{mcpPort}");

        async Task<HttpStatusCode> Status(HttpMethod method, string url, string? host = null)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Add(ApprovalEndpoints.KeyHeader, McpServerFixture.ApprovalKey);
            request.Headers.Add("Origin", site);
            if (host is not null) request.Headers.Host = host;
            return (await http.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.NotFound, await Status(HttpMethod.Post, $"{site}/mcp"));
        Assert.Equal(HttpStatusCode.NotFound, await Status(HttpMethod.Post, $"{site}/MCP/"));
        Assert.Equal(HttpStatusCode.NotFound, await Status(HttpMethod.Post, $"{site}/mcp", $"localhost:{mcpPort}")); // 假的 Host
        foreach (var old in new[] { "/approvals", "/company-rules" })
            foreach (var root in new[] { site, inside })
                Assert.Equal(HttpStatusCode.NotFound, await Status(HttpMethod.Get, root + old));
        Assert.Equal(HttpStatusCode.NotFound, await Status(HttpMethod.Post, $"{inside}/api/visitor"));
        Assert.Equal(HttpStatusCode.OK, await Status(HttpMethod.Post, $"{site}/api/visitor"));

        // 里面的端口能用，但一定要带访客的编号。
        var (visitor, _) = server.Services.GetRequiredService<VisitorRegistry>().Create()!.Value;
        async Task<CallToolResult> Propose(string? id)
        {
            var options = new HttpClientTransportOptions { Endpoint = new Uri($"{inside}/mcp") };
            if (id is not null) options.AdditionalHeaders = new Dictionary<string, string> { [CurrentWorkspace.VisitorHeader] = id };
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(options));
            return await client.CallToolAsync("propose_change", Arguments());
        }
        Assert.Contains("header is required", Text(await Propose(null)));
        Assert.Contains("does not exist or has expired", Text(await Propose("")));
        Assert.True((await Propose(visitor.Id.ToString())).IsError is not true);
        Assert.Single(visitor.Workspace.Proposals.All);
        Assert.Null(server.Services.GetService<MainWorkspace>());
    }

    // ---- 帮手 ----

    private void AssertRealDataUntouched()
    {
        Assert.Equal(0, _server.Management.Writes);
        Assert.Empty(_server.Services.GetRequiredService<MainWorkspace>().Workspace.Proposals.All);
        Assert.Empty(Directory.GetFiles(_server.ProposalFolder, "*", SearchOption.AllDirectories));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<Browser> StartAsync() => await ToBrowserAsync(await SendAsync(HttpMethod.Post, "/api/visitor", null, null, Site));

    private static async Task<Browser> ToBrowserAsync(HttpResponseMessage response) =>
        new(response.Headers.GetValues("Set-Cookie").Single().Split(';')[0], (string)(await JsonAsync(response))["csrfToken"]!);

    private Task<HttpResponseMessage> SendAsync(Browser browser, HttpMethod method, string path, object? body = null) =>
        SendAsync(method, path, browser.Cookie, browser.Csrf, Site, body);

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? cookie, string? csrf, string? origin, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        if (csrf is not null) request.Headers.Add(VisitorEndpoints.CsrfHeader, csrf);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (body is not null) request.Content = JsonContent.Create(body);
        return _server.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Site), HandleCookies = false }).SendAsync(request);
    }

    private async Task<JsonArray> ProposalsAsync(Browser browser) => (await JsonAsync(await SendAsync(browser, HttpMethod.Get, "/api/proposals"))).AsArray();

    private async Task<JsonNode> SuccessAsync(Browser browser, string id, string action) =>
        await JsonAsync(await SendAsync(browser, HttpMethod.Post, $"/api/proposals/{id}/{action}"));

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    private static Dictionary<string, object?> Arguments(string field = "body", string newValue = NewBody) => new()
    {
        ["entryId"] = "soup-01-page", ["field"] = field, ["locale"] = "en-CA", ["newValue"] = newValue,
        ["reason"] = "The soup has 382 mg of sodium per serving.", ["quotes"] = new[] { Citations.SodiumLow.Quote }
    };

    private async Task<string> ProposeAsync(Browser browser, string field = "body", string newValue = NewBody)
    {
        var result = await CallAsync(browser.Id, "propose_change", Arguments(field, newValue));
        Assert.True(result.IsError is not true, Text(result));
        return (string)JsonNode.Parse(Text(result))!["id"]!;
    }

    private async Task<string> ToolErrorAsync(string? visitorId, string tool, Dictionary<string, object?> arguments)
    {
        var result = await CallAsync(visitorId, tool, arguments);
        Assert.True(result.IsError, Text(result));
        return Text(result);
    }

    private async Task<CallToolResult> CallAsync(string? visitorId, string tool, Dictionary<string, object?> arguments)
    {
        var http = _server.CreateClient();
        if (visitorId is not null) http.DefaultRequestHeaders.Add(CurrentWorkspace.VisitorHeader, visitorId);
        await using var client = await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp") }, http, ownsHttpClient: true));
        return await client.CallToolAsync(tool, arguments);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}
