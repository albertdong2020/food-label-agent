using System.Text.Json;
using FoodLabel.McpServer.Limits;

namespace FoodLabel.McpServer.Runs;

public enum AgentResult { Waiting, Finished, LimitReached, ProgressLost, Failed }

/// <param name="Tokens">实际用了多少。null 表示不知道，预扣的就不退。</param>
public sealed record AgentOutcome(AgentResult Result, long? Tokens, JsonElement? Report = null);

/// <param name="RunId">agent 调用工具时，要放在 X-Run-Id 请求头里。</param>
/// <param name="Continue">false：从头开始；true：人处理完建议了，接着做。</param>
public sealed record AgentTask(Guid RunId, RunChange Change, bool Continue, WorkLimit Limit);

public interface IAgent
{
    /// <summary>运行到停下等批准，或者结束。</summary>
    /// <param name="onStep">每做完一步，报告一次。</param>
    Task<AgentOutcome> RunAsync(AgentTask task, Action<string> onStep, CancellationToken cancellationToken);
}

/// <summary>Python 的 HTTP 服务在 7c 才有，之前先用这个：每次都说没有完成，不花 token。</summary>
public sealed class UnavailableAgent : IAgent
{
    public Task<AgentOutcome> RunAsync(AgentTask task, Action<string> onStep, CancellationToken cancellationToken) =>
        Task.FromResult(new AgentOutcome(AgentResult.Failed, 0));
}
