using System.Text.Json;
using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Notices;

namespace FoodLabel.McpServer.Runs;

public enum AgentResult
{
    Waiting,
    Finished,
    LimitReached,
    TimedOut,
    ProgressLost,
    /// <summary>Azure 的内容过滤拦下了一段文字。正常的话也可能被拦，见 docs/decisions.md 第 68 条。</summary>
    Filtered,
    /// <summary>连不上 agent，什么都没有开始。</summary>
    Unavailable,
    Failed
}

/// <param name="Tokens">实际用了多少。null 表示不知道，预扣的就不退。</param>
public sealed record AgentOutcome(AgentResult Result, long? Tokens, JsonElement? Report = null);

/// <param name="By">谁做的：model 或 code。</param>
/// <param name="Text">做了什么，一句英语。</param>
/// <param name="Input">模型看到了什么，或者工具的参数。</param>
/// <param name="Output">模型的回答，或者工具的结果。</param>
public sealed record AgentStep(string By, string Text, int? Tokens = null, JsonElement? Input = null, JsonElement? Output = null);

/// <param name="RunId">agent 调用工具时，要放在 X-Run-Id 请求头里。</param>
/// <param name="Continue">false：从头开始；true：人处理完建议了，接着做。</param>
public sealed record AgentTask(Guid RunId, RunChange Change, bool Continue, WorkLimit Limit);

/// <param name="Form">核对以后的表单。null 表示没有读成。</param>
public sealed record NoticeOutcome(NoticeForm? Form, long? Tokens);

public interface IAgent
{
    /// <summary>读一封变更通知，返回给人确认的表单。</summary>
    Task<NoticeOutcome> ReadNoticeAsync(string text, WorkLimit limit, CancellationToken cancellationToken);

    /// <summary>运行到停下等批准，或者结束。</summary>
    /// <param name="onStep">每做完一步，报告一次。</param>
    Task<AgentOutcome> RunAsync(AgentTask task, Action<AgentStep> onStep, CancellationToken cancellationToken);
}
