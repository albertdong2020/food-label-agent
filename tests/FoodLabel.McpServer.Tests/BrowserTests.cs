using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Notices;
using FoodLabel.McpServer.Runs;
using FoodLabel.McpServer.Visitors;
using FoodLabel.Rules;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>假的 agent：做什么由测试决定。默认马上结束。</summary>
public sealed class FakeAgent : IAgent
{
    public delegate Task<AgentOutcome> Work(AgentTask task, Action<AgentStep> onStep, CancellationToken cancellationToken);

    public Work Script { get; set; } = (_, _, _) => Task.FromResult(new AgentOutcome(AgentResult.Finished, 0));
    public ConcurrentQueue<AgentTask> Tasks { get; } = new();

    public Func<string, Task<NoticeOutcome>> ReadNotice { get; set; } = _ => Task.FromResult(new NoticeOutcome(null, 0));

    public Task<NoticeOutcome> ReadNoticeAsync(string text, WorkLimit limit, CancellationToken cancellationToken) => ReadNotice(text).WaitAsync(cancellationToken);

    public Task<AgentOutcome> RunAsync(AgentTask task, Action<AgentStep> onStep, CancellationToken cancellationToken)
    {
        Tasks.Enqueue(task);
        return Script(task, onStep, cancellationToken);
    }
}

/// <summary>像浏览器一样用页面的接口，像 agent 一样调用工具。每个测试用一个新的 server。</summary>
public abstract class BrowserTests : IDisposable
{
    protected const string Site = "https://localhost";
    protected const string NewBody = "Ripe tomatoes simmered with onion and garlic until smooth.";

    protected McpServerFixture Server { get; init; } = new();

    public void Dispose()
    {
        Server.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>一位访客的浏览器。</summary>
    protected sealed record Browser(string Cookie, string Csrf)
    {
        public string Id => Cookie.Split('=')[1].Split('.')[0];
    }

    protected void AssertRealDataUntouched()
    {
        Assert.Equal(0, Server.Management.Writes);
        Assert.Empty(Server.Services.GetRequiredService<MainWorkspace>().Workspace.Proposals.All);
        // usage 里只有当天的 token 用量。
        Assert.DoesNotContain(Directory.GetFiles(Server.ProposalFolder, "*", SearchOption.AllDirectories), f => Path.GetFileName(Path.GetDirectoryName(f)) != "usage");
    }

    protected async Task<Browser> StartAsync() => await ToBrowserAsync(await SendAsync(HttpMethod.Post, "/api/visitor", null, null, Site));

    protected static async Task<Browser> ToBrowserAsync(HttpResponseMessage response) =>
        new(response.Headers.GetValues("Set-Cookie").Single().Split(';')[0], (string)(await JsonAsync(response))["csrfToken"]!);

    protected Task<HttpResponseMessage> SendAsync(Browser browser, HttpMethod method, string path, object? body = null) =>
        SendAsync(method, path, browser.Cookie, browser.Csrf, Site, body);

    protected Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? cookie, string? csrf, string? origin, object? body = null, McpServerFixture? server = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        if (csrf is not null) request.Headers.Add(VisitorEndpoints.CsrfHeader, csrf);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (body is not null) request.Content = JsonContent.Create(body);
        return (server ?? Server).CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Site), HandleCookies = false }).SendAsync(request);
    }

    protected async Task<JsonArray> ProposalsAsync(Browser browser) => (await JsonAsync(await SendAsync(browser, HttpMethod.Get, "/api/proposals"))).AsArray();

    protected async Task<JsonNode> SuccessAsync(Browser browser, string id, string action) =>
        await JsonAsync(await SendAsync(browser, HttpMethod.Post, $"/api/proposals/{id}/{action}"));

    protected static async Task<JsonNode> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    protected static Dictionary<string, object?> Arguments(string field = "body", string newValue = NewBody) => new()
    {
        ["entryId"] = "soup-01-page", ["field"] = field, ["locale"] = "en-CA", ["newValue"] = newValue,
        ["reason"] = "The soup has 382 mg of sodium per serving.", ["quotes"] = new[] { Citations.SodiumLow.Quote }
    };

    /// <summary>调用一个工具。runId 是请求头里的编号，null 就不带。</summary>
    protected async Task<CallToolResult> CallToolAsync(string? runId, string tool, Dictionary<string, object?> arguments, McpServerFixture? server = null)
    {
        var http = (server ?? Server).CreateClient();
        if (runId is not null) http.DefaultRequestHeaders.Add(CurrentWorkspace.RunHeader, runId);
        await using var client = await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp") }, http, ownsHttpClient: true));
        return await client.CallToolAsync(tool, arguments);
    }

    protected static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    protected static string Error(CallToolResult result)
    {
        Assert.True(result.IsError, Text(result));
        return Text(result);
    }

    protected static string ProposalId(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return (string)JsonNode.Parse(Text(result))!["id"]!;
    }
}
