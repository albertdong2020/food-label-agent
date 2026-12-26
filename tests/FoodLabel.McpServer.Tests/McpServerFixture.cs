using System.Collections.Concurrent;
using FoodLabel.Content;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Runs;
using FoodLabel.McpServer.Visitors;
using FoodLabel.Retrieval;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace FoodLabel.McpServer.Tests;

/// <summary>在内存里启动真正的 server，用真正的 MCP client 连接。只有 Contentful 和 Azure 是假的。</summary>
public sealed class McpServerFixture : WebApplicationFactory<Program>
{
    public static readonly string Root = FindRoot();
    public static readonly IReadOnlyList<ProductFile> Files = ProductFileLoader.LoadFolder(Path.Combine(Root, "data", "products"));

    public const string ApprovalKey = "secret-approval-key-0123456789abcdef";

    /// <summary>这些都不能出现在日志或返回内容里。</summary>
    public static readonly string[] Secrets = [ApprovalKey, "secret-delivery-token", FakeManagementApi.Token];

    public FakeDeliveryApi Contentful { get; } = new();
    public FakeManagementApi Management { get; } = new();
    public LogRecorder Logs { get; } = new();
    public FakeAgent Agent { get; } = new();
    /// <summary>填了就不用假的 agent，连这个网址上的 Python 服务。</summary>
    public string? AgentUrl { get; init; }
    /// <summary>线上的设置：没有批准密钥，也没有能写 Contentful 的 token。</summary>
    public (int Port, int McpPort)? PublicPorts { get; init; }
    /// <summary>App Service 会打开 .NET 自带的开关，由它先处理 X-Forwarded-For。</summary>
    public bool PlatformReadsAddress { get; init; }
    /// <summary>线上可以登录，也有能写 Contentful 的 token。要和 PublicPorts 一起用。</summary>
    public FakeMicrosoft? Microsoft { get; init; }
    public TestTime Time { get; } = new();
    public string ProposalFolder { get; init; } = Directory.CreateTempSubdirectory("proposals-").FullName;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Contentful:SpaceId", "space1");
        builder.UseSetting("Contentful:DeliveryToken", "secret-delivery-token");
        builder.UseSetting("Contentful:ManagementToken", PublicPorts is null || Microsoft is not null ? FakeManagementApi.Token : "");
        builder.UseSetting("Approval:Key", PublicPorts is null ? ApprovalKey : "");
        if (PublicPorts is var (port, mcpPort))
        {
            builder.UseSetting("Site:Public", "true");
            builder.UseSetting("FORWARDEDHEADERS_ENABLED", PlatformReadsAddress ? "true" : "false");
            builder.UseSetting("Limits:Folder", Path.Combine(ProposalFolder, "usage"));
            builder.UseSetting("Site:Port", port.ToString());
            builder.UseSetting("Site:McpPort", mcpPort.ToString());
            if (Microsoft is not null)
            {
                builder.UseSetting("Owner:TenantId", FakeMicrosoft.Tenant);
                builder.UseSetting("Owner:ClientId", FakeMicrosoft.Client);
                builder.UseSetting("Owner:ObjectId", FakeMicrosoft.Albert);
            }
        }
        builder.UseSetting("Proposals:Folder", ProposalFolder);
        if (AgentUrl is not null) builder.UseSetting("Agent:Url", AgentUrl);
        builder.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        builder.UseSetting("AzureOpenAI:Endpoint", "https://example.openai.azure.com");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Time);
            if (Microsoft is not null) services.PostConfigure<OpenIdConnectOptions>(OwnerSignIn.Scheme, Microsoft.Configure);
            if (AgentUrl is null) services.AddSingleton<IAgent>(Agent);
            services.AddHttpClient("contentful").ConfigurePrimaryHttpMessageHandler(() => Contentful);
            services.AddHttpClient("contentful-management").ConfigurePrimaryHttpMessageHandler(() => Management);
            services.AddSingleton<IPassageSearch>(new KeywordSearch(PassageBuilder.LoadFolder(Path.Combine(Root, "docs", "sources", "2026-12-24"), 1200)));
        });
    }

    public async Task<McpClient> ConnectAsync() => await McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp") }, CreateClient(), ownsHttpClient: true));

    /// <summary>像人一样调用批准接口。</summary>
    public Task<HttpResponseMessage> DecideAsync(object id, string action, string? key = ApprovalKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/approvals/{id}/{action}");
        if (key is not null) request.Headers.Add(ApprovalEndpoints.KeyHeader, key);
        return CreateClient().SendAsync(request);
    }

    /// <summary>旧的接口，线上不能有。</summary>
    public Task<HttpResponseMessage> DecideOldAsync(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add(ApprovalEndpoints.KeyHeader, ApprovalKey);
        return CreateClient().SendAsync(request);
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "data", "products"))) return dir.FullName;
        throw new DirectoryNotFoundException("找不到 data/products");
    }
}

/// <summary>可以往后拨的时钟。</summary>
public sealed class TestTime : TimeProvider
{
    public TimeSpan Ahead { get; set; }
    /// <summary>定时器快多少倍。测超时的时候不用真的等 3 分钟。</summary>
    public int Speed { get; set; } = 1;
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? dueTime / Speed : dueTime, period);
}

public sealed class LogRecorder : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> _lines = new();

    public string Text => string.Join('\n', _lines);

    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) =>
        _lines.Enqueue($"{format(state, error)} {error}");
    public void Dispose() { }
}
