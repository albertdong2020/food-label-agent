using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Runs;
using FoodLabel.McpServer.Visitors;
using FoodLabel.Rules;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>第 7 阶段的通过标准 7、8：没有凭证不能批准；访客之间互相看不到，也碰不到 Contentful。每个测试用一个新的 server。</summary>
public sealed class VisitorTests : BrowserTests
{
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

    /// <summary>批准后的样子只给批准的那位访客看，撤销后就没有了。</summary>
    [Fact]
    public async Task Only_the_visitor_who_approved_a_text_sees_it_on_the_product_page()
    {
        var (anna, ben) = (await StartAsync(), await StartAsync());
        var published = await ProductAsync(null);
        var id = await ProposeAsync(anna);
        Assert.Null((await ProductAsync(anna))["yours"]); // 还没有批准

        await SuccessAsync(anna, id, "approve");
        var view = await ProductAsync(anna);
        Assert.Equal(NewBody, (string)view["yours"]!["pages"]!.AsArray().Single(p => (string)p!["id"]! == "soup-01-page")!["body"]!["en-CA"]!);
        Assert.True(JsonNode.DeepEquals(view["published"]!["product"], view["yours"]!["product"]));
        Assert.True(JsonNode.DeepEquals(published["published"], view["published"]));
        Assert.Null((await ProductAsync(ben))["yours"]);
        Assert.Null((await ProductAsync(null))["yours"]);

        await SuccessAsync(anna, id, "undo");
        Assert.Null((await ProductAsync(anna))["yours"]);

        async Task<JsonNode> ProductAsync(Browser? browser) => await JsonAsync(await SendAsync(HttpMethod.Get, "/api/products/soup-01", browser?.Cookie, null, null));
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
    [InlineData("the id of the visitor")]
    public async Task A_wrong_run_id_never_falls_back_to_the_real_workspace(string id)
    {
        if (id == "the id of the visitor") id = (await StartAsync()).Id;
        Assert.Contains("does not exist or has ended", Error(await CallToolAsync(id, "propose_change", Arguments())));
        Assert.Contains("does not exist or has ended", Error(await CallToolAsync(id, "get_company_rules", [])));
        AssertRealDataUntouched();
    }

    [Fact]
    public async Task Everything_is_gone_after_two_hours()
    {
        var anna = await StartAsync();
        var id = await ProposeAsync(anna);
        Server.Time.Ahead = VisitorRegistry.Lifetime - TimeSpan.FromMinutes(1);
        Assert.Single(await ProposalsAsync(anna));

        var (run, stop) = OpenRun(Server, Guid.Parse(anna.Id));
        Server.Time.Ahead = VisitorRegistry.Lifetime + TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(anna, HttpMethod.Post, $"/api/proposals/{id}/approve")).StatusCode);
        Assert.Contains("has ended", Error(await CallToolAsync(run.ToString(), "get_proposal", new() { ["proposalId"] = id })));
        await stop();

        var visitors = Server.Services.GetRequiredService<VisitorRegistry>();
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
        Assert.Equal(0, Server.Management.Writes);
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
            Server.Logs.Text
        ];
        Assert.Contains(id, Server.Logs.Text); // 确认真的录到了日志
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
        var visitors = Server.Services.GetRequiredService<VisitorRegistry>();
        for (var i = 0; i < VisitorRegistry.MaxVisitors; i++) Assert.NotNull(visitors.Create());
        Assert.Null(visitors.Create());
        Server.Time.Ahead = VisitorRegistry.Lifetime;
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

        // 里面的端口能用，但一定要带运行的编号。
        var (visitor, _) = server.Services.GetRequiredService<VisitorRegistry>().Create()!.Value;
        async Task<CallToolResult> Propose(string? id)
        {
            var options = new HttpClientTransportOptions { Endpoint = new Uri($"{inside}/mcp") };
            if (id is not null) options.AdditionalHeaders = new Dictionary<string, string> { [CurrentWorkspace.RunHeader] = id };
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(options));
            return await client.CallToolAsync("propose_change", Arguments());
        }
        Assert.Contains("header is required", Text(await Propose(null)));
        Assert.Contains("does not exist or has ended", Text(await Propose("")));
        var (run, stop) = OpenRun(server, visitor.Id);
        Assert.True((await Propose(run.ToString())).IsError is not true);
        await stop();
        Assert.Single(visitor.Workspace.Proposals.All);
        Assert.Null(server.Services.GetService<MainWorkspace>());
    }

    // ---- 帮手 ----

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<string> ProposeAsync(Browser browser, string field = "body", string newValue = NewBody) =>
        ProposalId(await CallAsync(browser.Id, "propose_change", Arguments(field, newValue)));

    private async Task<string> ToolErrorAsync(string? visitorId, string tool, Dictionary<string, object?> arguments) =>
        Error(await CallAsync(visitorId, tool, arguments));

    /// <summary>为这位访客开一次运行，由 agent 调用一个工具，然后结束。null 就是 Albert 在自己电脑上用。</summary>
    private async Task<CallToolResult> CallAsync(string? visitorId, string tool, Dictionary<string, object?> arguments)
    {
        if (visitorId is null) return await CallToolAsync(null, tool, arguments);
        var (run, stop) = OpenRun(Server, Guid.Parse(visitorId));
        var result = await CallToolAsync(run.ToString(), tool, arguments);
        await stop();
        return result;
    }

    /// <summary>直接向 RunService 开始，每次换一个 IP，不受限次影响。</summary>
    private static (Guid Run, Func<Task> Stop) OpenRun(McpServerFixture server, Guid visitorId)
    {
        var done = new TaskCompletionSource();
        server.Agent.Script = async (_, _, stop) =>
        {
            await done.Task.WaitAsync(stop);
            return new AgentOutcome(AgentResult.Finished, 0);
        };
        var visitor = server.Services.GetRequiredService<VisitorRegistry>().Find(visitorId)!;
        var runs = server.Services.GetRequiredService<RunService>();
        var change = new RunChange("test", "soup-01", "test", new FormulaChange(CalciumMilligrams: Random.Shared.Next()));
        var run = runs.Start(visitor.Workspace, visitor.ExpiresAt, change, new IPAddress(Random.Shared.NextInt64(1, uint.MaxValue))).Run!.Id;
        return (run, async () =>
        {
            done.SetResult();
            while (visitor.Workspace.Runs.Find(run)!.Status == RunStatus.Running) await Task.Delay(5);
        });
    }
}
