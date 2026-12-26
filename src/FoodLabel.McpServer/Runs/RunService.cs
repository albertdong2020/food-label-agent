using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Proposals;

namespace FoodLabel.McpServer.Runs;

/// <param name="Run">这次运行现在的样子。</param>
/// <param name="Problem">没有开始的原因，给访客看；null 表示已经开始，或者本来就有。</param>
/// <param name="Started">true：agent 刚刚开始工作；false：什么也没有启动。</param>
public sealed record RunResult(Run? Run, string? Problem = null, TimeSpan? RetryAfter = null, bool Started = false);

/// <summary>
/// 开始和继续运行。一个人的运行都在他自己的 Workspace.Runs 里，改变状态时锁住它，所以连点两下只会开始一次。
/// </summary>
public sealed class RunService(IAgent agent, UsageLimiter limiter, TimeProvider time, IHostApplicationLifetime app, ILogger<RunService> logger)
{
    private const string CancelNote = "Cancelled: the run that made this suggestion did not finish.";

    // agent 正在工作的运行，和它属于谁。归属在开始时固定，不会再变。
    private readonly ConcurrentDictionary<Guid, (Workspace Workspace, DateTimeOffset Expires)> _running = new();

    /// <summary>这个编号能用哪一份数据。只在 agent 工作时有效，停下或失败以后，迟到的调用都不接受。</summary>
    public Workspace? FindRunning(Guid id) => _running.TryGetValue(id, out var owner) && owner.Expires > time.GetUtcNow() ? owner.Workspace : null;

    public RunResult Start(Workspace workspace, DateTimeOffset expires, RunChange change, IPAddress? address)
    {
        lock (workspace.Runs)
        {
            var open = workspace.Runs.All.Where(r => r.IsOpen).ToList();
            if (open.FirstOrDefault(r => r.Change.IsSame(change)) is { } same) return new(same);
            if (open.FirstOrDefault(r => r.Status == RunStatus.Running) is { } other)
                return new(other, "The agent is still working on another change. Please wait until it stops.");

            var start = limiter.TryStart(WorkKind.Run, address);
            if (start.Work is not { } work) return new(null, start.Problem, start.RetryAfter);
            return Begin(workspace, expires, new Run(Guid.NewGuid(), change, time.GetUtcNow(), RunStatus.Running, [], [], []), work, isContinue: false);
        }
    }

    /// <summary>人处理完全部建议以后，接着做。不在等批准的，原样返回，什么也不做。</summary>
    public RunResult Continue(Workspace workspace, DateTimeOffset expires, Guid id)
    {
        lock (workspace.Runs)
        {
            if (workspace.Runs.Find(id) is not { } run) return new(null, "This run does not exist.");
            if (run.Status != RunStatus.Waiting) return new(run);

            var proposals = run.Proposals.Select(workspace.Proposals.Find).OfType<Proposal>().ToList();
            if (proposals.Any(p => p.Status is ProposalStatus.Pending or ProposalStatus.Applying or ProposalStatus.Undoing))
                return new(run, "Please approve or reject every suggestion first.");

            // 只有新写了拒绝原因的才要用模型。其他情况只是收尾，当天额度用完了也能做。
            var needsModel = proposals.Any(p => p is { Status: ProposalStatus.Rejected, Note: not null } && !run.Handled.Contains(p.Id));
            var start = limiter.TryStart(needsModel ? WorkKind.Continue : WorkKind.Finish, null);
            if (start.Work is not { } work) return new(run, start.Problem, start.RetryAfter);
            return Begin(workspace, expires, run with { Status = RunStatus.Running, Handled = run.Proposals }, work, isContinue: true);
        }
    }

    /// <summary>记下 agent 刚提的建议属于哪次运行。运行已经停了就作废这条建议，返回 false。</summary>
    public async Task<bool> AddProposalAsync(Workspace workspace, Guid runId, Guid proposalId)
    {
        lock (workspace.Runs)
        {
            if (_running.ContainsKey(runId))
            {
                Update(workspace, runId, r => r.Proposals.Contains(proposalId) ? r : r with { Proposals = [.. r.Proposals, proposalId] });
                return true;
            }
        }
        await CancelAsync(workspace, runId, [proposalId]);
        return false;
    }

    private RunResult Begin(Workspace workspace, DateTimeOffset expires, Run run, Work work, bool isContinue)
    {
        workspace.Runs.Save(run);
        _running[run.Id] = (workspace, expires);
        logger.LogInformation("运行 {Id}（{Change}）：{Action}", run.Id, run.Change.Id, isContinue ? "继续" : "开始");
        // 在后台做，页面自己来查进度。访客关掉页面也不会中断。
        _ = Task.Run(() => WorkAsync(workspace, new AgentTask(run.Id, run.Change, isContinue, work.Limit), work));
        return new(run, Started: true);
    }

    private async Task WorkAsync(Workspace workspace, AgentTask task, Work work)
    {
        const string tooLong = "The agent took too long, so it was stopped.";
        var (status, problem, report) = (RunStatus.Failed, (string?)"The agent stopped because of an error.", (JsonElement?)null);
        using (work) // 先让出位置，再改状态，否则页面一看到结束就重新运行，会被自己挡住
        {
            using var timeout = new CancellationTokenSource(task.Limit.MaxTime, time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, app.ApplicationStopping);
            try
            {
                // WaitAsync：agent 不理会取消时，也照样按时停下。
                var outcome = await agent.RunAsync(task, step => AddStep(workspace, task.RunId, step), stop.Token).WaitAsync(stop.Token);
                if (outcome.Tokens is { } tokens) work.Finish(tokens);
                (status, problem) = outcome.Result switch
                {
                    AgentResult.Waiting => (RunStatus.Waiting, null),
                    AgentResult.Finished => (RunStatus.Finished, null),
                    AgentResult.LimitReached => (RunStatus.Failed, "The agent reached the limit for one run, so it was stopped."),
                    AgentResult.TimedOut => (RunStatus.Failed, tooLong),
                    AgentResult.Filtered => (RunStatus.Failed, "The content filter of the AI service refused a text in this run. That can happen with ordinary sentences too. If you gave a reason, try other words."),
                    AgentResult.Unavailable => (RunStatus.Failed, "The agent is not available right now."),
                    AgentResult.ProgressLost => (RunStatus.Lost, "The agent was restarted and lost its progress."),
                    _ => (status, problem)
                };
                report = outcome.Report;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                problem = tooLong;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "运行 {Id} 出错", task.RunId);
            }
        }
        await EndAsync(workspace, task.RunId, status, problem, report);
    }

    private async Task EndAsync(Workspace workspace, Guid id, RunStatus status, string? problem, JsonElement? report)
    {
        Run run;
        lock (workspace.Runs) // 从这里起，工具不再接受这个编号
        {
            _running.TryRemove(id, out _);
            run = workspace.Runs.Find(id)!;
        }
        try
        {
            if (problem is not null) await CancelAsync(workspace, id, run.Proposals);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "运行 {Id} 的建议没有全部作废", id);
        }
        finally
        {
            lock (workspace.Runs)
                Update(workspace, id, r => r with
                {
                    Status = status, Report = report ?? r.Report, // 继续时出错，上次的报告还能看
                    Problem = problem is null ? null : problem + " Suggestions that were still waiting are cancelled, and changes you approved are kept. You can run it again."
                });
            logger.LogInformation("运行 {Id}：{Status}", id, status);
        }
    }

    /// <summary>作废还没有处理的建议。别的运行也提了同一条、还在等的，不动。</summary>
    private static async Task CancelAsync(Workspace workspace, Guid runId, IReadOnlyList<Guid> proposals)
    {
        var shared = workspace.Runs.All.Where(r => r.Id != runId && r.IsOpen).SelectMany(r => r.Proposals).ToHashSet();
        foreach (var id in proposals.Where(p => !shared.Contains(p))) await workspace.Proposals.CancelAsync(id, CancelNote);
    }

    private void AddStep(Workspace workspace, Guid id, AgentStep step)
    {
        lock (workspace.Runs)
            if (_running.ContainsKey(id)) Update(workspace, id, r => r with { Steps = [.. r.Steps, new RunStep(time.GetUtcNow(), step.By, step.Text, step.Tokens, step)] });
    }

    private static void Update(Workspace workspace, Guid id, Func<Run, Run> change) => workspace.Runs.Save(change(workspace.Runs.Find(id)!));
}
