using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Azure.Identity;
using FoodLabel.Content;
using FoodLabel.McpServer;
using FoodLabel.McpServer.CompanyRules;
using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Notices;
using FoodLabel.McpServer.Pages;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Runs;
using FoodLabel.McpServer.Tools;
using FoodLabel.McpServer.Visitors;
using FoodLabel.Retrieval;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using ModelContextProtocol;

var builder = WebApplication.CreateBuilder(args);

var site = builder.Configuration.GetSection("Site").Get<SiteOptions>() ?? new();
var owner = builder.Configuration.GetSection("Owner").Get<OwnerOptions>() ?? new();
var hasOwner = site.Public && owner.ClientId != "";
if (hasOwner && (owner.TenantId == "" || owner.ObjectId == "")) throw new InvalidOperationException("缺少 Owner:TenantId 或 Owner:ObjectId");
if (site.Public)
    builder.WebHost.ConfigureKestrel(o =>
    {
        o.ListenAnyIP(site.Port);
        o.ListenLocalhost(site.McpPort);
    });

// 缺少设置时启动就报错，不等到第一次调用。
builder.Services.AddOptions<ContentfulOptions>().BindConfiguration("Contentful").ValidateDataAnnotations()
    .Validate(o => site.Public && !hasOwner || o.ManagementToken != "", "缺少 Contentful:ManagementToken").ValidateOnStart();
if (!site.Public) builder.Services.AddOptions<ApprovalOptions>().BindConfiguration("Approval").ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<LimitOptions>().BindConfiguration("Limits").ValidateDataAnnotations()
    .Validate(o => !site.Public || o.Folder != "", "缺少 Limits:Folder").ValidateOnStart();
builder.Services.AddOptions<AgentOptions>().BindConfiguration("Agent");
builder.Services.AddOptions<ContentOptions>().BindConfiguration("Content");
builder.Services.AddOptions<ProposalOptions>().BindConfiguration("Proposals");
builder.Services.AddOptions<AzureOpenAIOptions>().BindConfiguration("AzureOpenAI").ValidateDataAnnotations().ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(RepositoryFiles.Find(builder.Environment.ContentRootPath));
builder.Services.AddHttpClient();

builder.Services.AddSingleton<IProductStore>(s => s.GetRequiredService<IOptions<ContentOptions>>().Value.Folder is { Length: > 0 } folder
    ? new FileProductStore(Path.Combine(s.GetRequiredService<RepositoryFiles>().Root, folder), allowProposals: site.Public)
    : new ContentfulProductStore(
        s.GetRequiredService<IHttpClientFactory>().CreateClient("contentful"), s.GetRequiredService<IOptions<ContentfulOptions>>(), s.GetRequiredService<TimeProvider>(),
        s.GetRequiredService<ILogger<ContentfulProductStore>>(),
        site.Public ? new FileProductStore(s.GetRequiredService<RepositoryFiles>().Products, allowProposals: true) : null));
builder.Services.AddHttpClient("contentful", c => c.Timeout = TimeSpan.FromSeconds(15)); // 页面在等

// 每位访客一份，全部在内存里，没有能写 Contentful 的 client。
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(s => new VisitorRegistry(
    () => NewWorkspace(s, new VisitorEntryStore(s.GetRequiredService<IProductStore>()), new MemoryRecords<Proposal>(), new MemoryRecords<CompanyRule>()),
    s.GetRequiredService<TimeProvider>()));
builder.Services.AddHostedService<VisitorCleanup>();
builder.Services.AddSingleton<CurrentWorkspace>();

builder.Services.AddSingleton(s =>
{
    var options = s.GetRequiredService<IOptions<LimitOptions>>().Value;
    return new DailyTokens(options.Folder is { Length: > 0 } folder ? folder : Path.Combine(ProposalFolder(s), "usage"),
        options.DailyTokens, s.GetRequiredService<TimeProvider>(), s.GetRequiredService<ILogger<DailyTokens>>());
});
builder.Services.AddSingleton<UsageLimiter>();
builder.Services.AddHttpClient(HttpAgent.ClientName, c => c.Timeout = Timeout.InfiniteTimeSpan); // 时间由 RunService 管
builder.Services.AddSingleton<IAgent, HttpAgent>();
builder.Services.AddSingleton<RunService>();
builder.Services.AddSingleton(s => new IngredientCatalog(s.GetRequiredService<RepositoryFiles>().Ingredients));

// Albert 的那一份。线上要登录才能用，而且不登记成 MainWorkspace：否则没带运行编号的工具调用也会用到它。
if (!site.Public) builder.Services.AddSingleton(s => new MainWorkspace(NewMainWorkspace(s)));
if (hasOwner)
{
    builder.Services.AddOwnerSignIn(owner);
    builder.Services.AddSingleton(s =>
    {
        var options = s.GetRequiredService<IOptions<ContentfulOptions>>().Value;
        var workspace = NewMainWorkspace(s);
        return new OwnerSessions(new VisitorRegistry(() => workspace, s.GetRequiredService<TimeProvider>(), isOwner: true), workspace,
            $"https://app.contentful.com/spaces/{options.SpaceId}/environments/{options.Environment}/entries/");
    });
}

// 整个程序只有这里建立能写入的 client。
static Workspace NewMainWorkspace(IServiceProvider s)
{
    var options = s.GetRequiredService<IOptions<ContentfulOptions>>().Value;
    var client = new ContentfulClient(s.GetRequiredService<IHttpClientFactory>().CreateClient("contentful-management"),
        options.SpaceId, options.Environment, options.ManagementToken);
    return NewWorkspace(s, new ContentfulEntryStore(client),
        new FileRecords<Proposal>(ProposalFolder(s)), new FileRecords<CompanyRule>(Path.Combine(ProposalFolder(s), "company-rules")));
}

static Workspace NewWorkspace(IServiceProvider s, IEntryStore entries, MemoryRecords<Proposal> proposals, MemoryRecords<CompanyRule> rules)
{
    var time = s.GetRequiredService<TimeProvider>();
    var service = new ProposalService(entries, proposals, s.GetRequiredService<IProductStore>(), s.GetRequiredService<RegulationLibrary>(),
        s.GetRequiredService<SourceVersions>(), time, s.GetRequiredService<ILogger<ProposalService>>());
    return new Workspace(service, new CompanyRuleService(rules, service, time, s.GetRequiredService<ILogger<CompanyRuleService>>()), new MemoryRecords<Run>());
}

static string ProposalFolder(IServiceProvider s) =>
    s.GetRequiredService<IOptions<ProposalOptions>>().Value.Folder is { Length: > 0 } folder ? folder : s.GetRequiredService<RepositoryFiles>().Proposals;

// 本机用 az login 的身份，部署后用 managed identity，两边都没有长期密钥。
builder.Services.AddSingleton<TokenCredential>(_ => new DefaultAzureCredential());
builder.Services.AddSingleton<IEmbedder>(s =>
{
    var options = s.GetRequiredService<IOptions<AzureOpenAIOptions>>().Value;
    var credential = s.GetRequiredService<TokenCredential>();
    var scope = new TokenRequestContext(["https://cognitiveservices.azure.com/.default"]);
    return new AzureEmbedder(s.GetRequiredService<IHttpClientFactory>().CreateClient("azure-openai"), options.Endpoint,
        async () => (await credential.GetTokenAsync(scope, CancellationToken.None)).Token, options.EmbeddingDeployment);
});
builder.Services.AddSingleton<RegulationLibrary>();
builder.Services.AddSingleton(s => new SourceVersions(s.GetRequiredService<RepositoryFiles>().Sources));
builder.Services.AddSingleton<IPassageSearch, RegulationSearch>();

// 返回给模型的 JSON：枚举写成文字，法语字母不转成 \u00e9，省 token 也方便引用原文。
var toolJson = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions)
{
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    Converters = { new JsonStringEnumConverter() }
};
builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "food-label", Version = "0.1.0" })
    // 每个请求都独立，server 不用记住会话。
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<ReadOnlyTools>(toolJson)
    .WithTools<ChangeTools>(toolJson)
    .WithTools<NoticeTools>(toolJson)
    .WithTools<ProposalTools>(toolJson)
    .WithTools<CompanyRuleTools>(toolJson);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

var app = builder.Build();
if (site.Public)
{
    // 限次要用访客真正的 IP。App Service 把它加在 X-Forwarded-For 的最后，前面的都可能是对方编的，所以只取最后一个。
    // App Service 会打开 .NET 自带的开关，做的是同一件事。那时不能再做一次，否则取到的是倒数第二个，也就是对方编的。
    if (!app.Configuration.GetValue<bool>("FORWARDEDHEADERS_ENABLED"))
    {
        var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1 };
        forwarded.KnownIPNetworks.Clear();
        forwarded.KnownProxies.Clear();
        app.UseForwardedHeaders(forwarded);
    }

    // 按连接实际用的端口判断。不看 Host 请求头，因为那是对方写的。
    app.Use((context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/mcp") == (context.Connection.LocalPort == site.McpPort)) return next(context);
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    });
}
app.UsePages();
if (hasOwner)
{
    app.UseAuthentication(); // 要在上面处理完请求头以后，否则登录后返回的网址会是 http
    app.MapOwnerSignIn();
    await app.Services.GetRequiredService<OwnerSessions>().CancelOldAsync();
}
app.MapMcp("/mcp");
// 下面都是给人用的，不是 MCP 工具，agent 在工具列表里看不到。
app.MapVisitors();
app.MapCatalog();
app.MapProducts();
app.MapHealth();
if (!site.Public)
{
    app.MapApprovals();
    app.MapCompanyRules();
}
app.Logger.LogInformation("产品内容来自 {Source}", app.Services.GetRequiredService<IOptions<ContentOptions>>().Value.Folder is { Length: > 0 } source ? $"本机文件夹 {source}{(site.Public ? "" : "，不能提修改建议")}" : "Contentful");
app.Run();
