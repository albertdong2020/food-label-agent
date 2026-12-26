using System.Text.Json.Nodes;
using FoodLabel.McpServer.Runs;
using Microsoft.Extensions.Options;

namespace FoodLabel.McpServer.Pages;

/// <summary>两个程序有没有启动、什么时候启动的。部署的检查脚本靠它看有没有重启过。不调用模型。</summary>
public static class HealthEndpoint
{
    public static void MapHealth(this WebApplication app)
    {
        var startedAt = app.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        app.MapGet("/api/health", async (HttpContext http, IHttpClientFactory clients, IOptions<AgentOptions> agent) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return new { startedAt, agentStartedAt = await AgentStartedAtAsync(clients, agent.Value.Url, http.RequestAborted) };
        });
    }

    /// <returns>null 表示连不上。</returns>
    private static async Task<string?> AgentStartedAtAsync(IHttpClientFactory clients, string url, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var answer = await clients.CreateClient(HttpAgent.ClientName).GetStringAsync(new Uri(new Uri(url), "/health"), stop.Token);
            return (string?)JsonNode.Parse(answer)?["startedAt"];
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
