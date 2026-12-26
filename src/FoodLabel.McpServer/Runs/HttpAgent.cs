using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace FoodLabel.McpServer.Runs;

/// <summary>调用 Python 的服务（agent/food_label_agent/service.py）。取消时断开连接，那边就会停下。</summary>
public sealed class HttpAgent(IHttpClientFactory clients, IOptions<AgentOptions> options) : IAgent
{
    public const string ClientName = "agent";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, // 没变的营养素不写
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>回答的一行：type 是 step 或 end，各用自己的几项。</summary>
    private sealed record Line(string Type, string? By, string? Text, int? Tokens, JsonElement? Input, JsonElement? Output, AgentResult? Result, JsonElement? Report);

    public async Task<AgentOutcome> RunAsync(AgentTask task, Action<AgentStep> onStep, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(options.Value.Url), "/runs"))
        {
            Content = JsonContent.Create(new
            {
                task.RunId, task.Change, task.Continue,
                Limit = new { task.Limit.MaxCalls, task.Limit.MaxTokens, MaxSeconds = task.Limit.MaxTime.TotalSeconds }
            }, options: Json)
        };

        HttpResponseMessage response;
        try
        {
            response = await clients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConnectionError)
        {
            return new(AgentResult.Unavailable, 0);
        }

        using (response)
        {
            response.EnsureSuccessStatusCode();
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
            while (await reader.ReadLineAsync(cancellationToken) is { } text)
            {
                var line = JsonSerializer.Deserialize<Line>(text, Json)!;
                if (line.Type == "end") return new(line.Result ?? AgentResult.Failed, line.Tokens, line.Report);
                onStep(new(line.By!, line.Text!, line.Tokens, line.Input, line.Output));
            }
        }
        throw new IOException("agent 没有说明结果就断开了");
    }
}
