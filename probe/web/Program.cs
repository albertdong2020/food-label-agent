// 第 7a 步的部署试验，见 docs/07-demo-and-deploy-design.md 第 9 节第 1 至 4 条。试完就删，不是正式的网站。
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using FoodLabel.Retrieval;
using Microsoft.AspNetCore.DataProtection;
using ModelContextProtocol.Server;

const int McpPort = 5190;
const string Agent = "http://localhost:8000";
var startedAt = DateTimeOffset.UtcNow;

var builder = WebApplication.CreateBuilder(args);
// 两个端口：页面用 App Service 指定的那个，对外；MCP 只在本机的 5190。
var publicPort = int.Parse(Environment.GetEnvironmentVariable("PORT") ?? "8080");
builder.WebHost.ConfigureKestrel(o =>
{
    o.ListenAnyIP(publicPort);
    o.ListenLocalhost(McpPort);
});
builder.Services.AddDataProtection();
builder.Services.AddHttpClient("agent", c => c.Timeout = TimeSpan.FromSeconds(100));
builder.Services.AddHttpClient();
builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<ProbeTools>();
var app = builder.Build();

// 按连接实际用的端口判断。不看 Host 请求头，因为那是对方写的。
app.Use(async (context, next) =>
{
    var isMcp = context.Request.Path.StartsWithSegments("/mcp");
    if (isMcp != (context.Connection.LocalPort == McpPort))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});
app.MapMcp("/mcp");

// 和正式的网站一样，把全部规范和向量放在内存里，否则内存的数字没有意义。
var endpoint = app.Configuration["AzureOpenAI:Endpoint"] ?? "";
var credential = new DefaultAzureCredential();
var azure = new AzureEmbedder(app.Services.GetRequiredService<IHttpClientFactory>().CreateClient(),
    endpoint is "" ? "https://not-configured.invalid" : endpoint,
    async () => (await credential.GetTokenAsync(new TokenRequestContext(["https://cognitiveservices.azure.com/.default"]))).Token, "embed-small");
var passages = PassageBuilder.LoadFolder(Path.Combine(AppContext.BaseDirectory, "sources"), 1200);
var cache = new CachedEmbedder(azure, Path.Combine(AppContext.BaseDirectory, "text-embedding-3-small.bin"), "text-embedding-3-small");
if (cache.CountMissing(passages.Select(VectorSearch.EmbeddingText)) is > 0 and var missing)
    throw new InvalidOperationException($"缺少 {missing} 段的向量，发布的文件不完整");
var search = await VectorSearch.CreateAsync(passages, cache, queryEmbedder: azure);

app.MapGet("/", () => "Deployment test. Nothing to see here.");

// 不调用模型，每分钟查一次用。
app.MapGet("/status", async (IHttpClientFactory http) => new
{
    web = new { startedAt, memoryMb = MemoryMb(), passages = passages.Count },
    agent = await Ask(http, "/status")
});

// 调用一次 gpt-large 和一次 embed-small。
app.MapGet("/probe", async (IHttpClientFactory http, IDataProtectionProvider protection, IConfiguration configuration) =>
{
    string webIdentity;
    try
    {
        webIdentity = (await search.SearchAsync("low in sodium", Language.English, 1)).Count == 1 ? "ok" : "没有结果";
    }
    catch (Exception ex)
    {
        webIdentity = Short(ex);
    }

    // 用一次默认的设置，看加密密钥存到了哪里。
    protection.CreateProtector("probe").Protect("x");
    const string keys = "/home/ASP.NET/DataProtection-Keys";
    // 标记只给 .NET。让 Python 在自己的环境变量里找这个值；它不是密钥，只是用来测试的一串字。
    var marker = configuration["Probe:OnlyForDotNet"] ?? "";
    return new
    {
        webIdentity,
        markerIsSet = marker != "",
        defaultLoginKeysInHome = Directory.Exists(keys) && Directory.EnumerateFiles(keys).Any(),
        agent = await Ask(http, $"/check?marker={Uri.EscapeDataString(marker)}")
    };
});

app.Run();

static long MemoryMb() => Process.GetCurrentProcess().WorkingSet64 / 1_000_000;

static string Short(Exception ex) => $"{ex.GetType().Name}: {(ex.Message.Length > 900 ? ex.Message[..900] : ex.Message)}";

static async Task<JsonNode> Ask(IHttpClientFactory http, string path)
{
    try
    {
        return JsonNode.Parse(await http.CreateClient("agent").GetStringAsync(Agent + path))!;
    }
    catch (Exception ex)
    {
        return new JsonObject { ["error"] = Short(ex) };
    }
}

[McpServerToolType]
public sealed class ProbeTools
{
    [McpServerTool(Name = "ping"), Description("Returns ok.")]
    public static string Ping() => """{"ok": true}""";
}
