using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Azure.Identity;
using FoodLabel.Content;
using FoodLabel.McpServer;
using FoodLabel.McpServer.CompanyRules;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Tools;
using FoodLabel.Retrieval;
using Microsoft.Extensions.Options;
using ModelContextProtocol;

var builder = WebApplication.CreateBuilder(args);

// 缺少设置时启动就报错，不等到第一次调用。
builder.Services.AddOptions<ContentfulOptions>().BindConfiguration("Contentful").ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<ApprovalOptions>().BindConfiguration("Approval").ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<ContentOptions>().BindConfiguration("Content");
builder.Services.AddOptions<ProposalOptions>().BindConfiguration("Proposals");
builder.Services.AddOptions<AzureOpenAIOptions>().BindConfiguration("AzureOpenAI").ValidateDataAnnotations().ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(RepositoryFiles.Find(builder.Environment.ContentRootPath));
builder.Services.AddHttpClient();

builder.Services.AddSingleton<IProductStore>(s => s.GetRequiredService<IOptions<ContentOptions>>().Value.Folder is { Length: > 0 } folder
    ? new FileProductStore(Path.Combine(s.GetRequiredService<RepositoryFiles>().Root, folder))
    : new ContentfulProductStore(
        s.GetRequiredService<IHttpClientFactory>().CreateClient("contentful"), s.GetRequiredService<IOptions<ContentfulOptions>>(), s.GetRequiredService<TimeProvider>()));

// 能写入的 client 只交给 ProposalService，工具拿不到。
builder.Services.AddSingleton(s =>
{
    var options = s.GetRequiredService<IOptions<ContentfulOptions>>().Value;
    var client = new ContentfulClient(s.GetRequiredService<IHttpClientFactory>().CreateClient("contentful-management"),
        options.SpaceId, options.Environment, options.ManagementToken);
    return new ProposalService(client, new ProposalFiles(ProposalFolder(s)),
        s.GetRequiredService<IProductStore>(), s.GetRequiredService<RegulationLibrary>(), s.GetRequiredService<SourceVersions>(), s.GetRequiredService<TimeProvider>(),
        s.GetRequiredService<ILogger<ProposalService>>());
});

builder.Services.AddSingleton(s => new CompanyRuleService(Path.Combine(ProposalFolder(s), "company-rules"),
    s.GetRequiredService<ProposalService>(), s.GetRequiredService<TimeProvider>(), s.GetRequiredService<ILogger<CompanyRuleService>>()));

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
    .WithTools<ProposalTools>(toolJson)
    .WithTools<CompanyRuleTools>(toolJson);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

var app = builder.Build();
app.MapMcp("/mcp");
// 给人用的，不是 MCP 工具，agent 在工具列表里看不到。
app.MapApprovals();
app.MapCompanyRules();
app.Logger.LogInformation("产品内容来自 {Source}", app.Services.GetRequiredService<IOptions<ContentOptions>>().Value.Folder is { Length: > 0 } source ? $"本机文件夹 {source}，不能提修改建议" : "Contentful");
app.Run();
