using FoodLabel.McpServer.CompanyRules;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Runs;
using ModelContextProtocol;

namespace FoodLabel.McpServer;

/// <summary>一个人的全部修改建议、公司规定和运行，以及批准以后写到哪里。访客各有一份，互相看不到。</summary>
public sealed record Workspace(ProposalService Proposals, CompanyRuleService Rules, MemoryRecords<Run> Runs);

/// <summary>Albert 的那一份，写真正的 Contentful。线上没有。</summary>
public sealed record MainWorkspace(Workspace Workspace);

/// <summary>
/// 工具这次该用哪一份。运行的编号放在请求头里，不是工具的参数，所以模型看不到，也改不了。
/// </summary>
public sealed class CurrentWorkspace(IHttpContextAccessor http, RunService runs, MainWorkspace? main = null)
{
    public const string RunHeader = "X-Run-Id";

    public Workspace Get() => Find().Workspace;

    /// <summary>提一条建议，并记下属于哪次运行。</summary>
    public async Task<Proposal> ProposeAsync(Func<ProposalService, Task<Proposal>> propose)
    {
        var (workspace, run) = Find();
        var proposal = await propose(workspace.Proposals);
        // 存建议的同时，运行可能刚好超时。
        if (run is { } id && !await runs.AddProposalAsync(workspace, id, proposal.Id)) throw Ended();
        return proposal;
    }

    private (Workspace Workspace, Guid? Run) Find()
    {
        // 有这个请求头，就只能用那次运行的数据。编号不对或已经停了就报错，绝不改用 Albert 的那一份。
        if (http.HttpContext?.Request.Headers.TryGetValue(RunHeader, out var value) == true)
            return Guid.TryParse(value, out var id) && runs.FindRunning(id) is { } workspace ? (workspace, id) : throw Ended();

        return (main?.Workspace ?? throw new McpException($"The {RunHeader} header is required."), null);
    }

    private static McpException Ended() => new("This run does not exist or has ended.");
}
