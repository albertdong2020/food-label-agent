using FoodLabel.McpServer.CompanyRules;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Visitors;
using ModelContextProtocol;

namespace FoodLabel.McpServer;

/// <summary>一个人的全部修改建议和公司规定，以及批准以后写到哪里。访客各有一份，互相看不到。</summary>
public sealed record Workspace(ProposalService Proposals, CompanyRuleService Rules);

/// <summary>Albert 的那一份，写真正的 Contentful。线上没有。</summary>
public sealed record MainWorkspace(Workspace Workspace);

/// <summary>
/// 工具这次该用哪一份。访客的编号放在请求头里，不是工具的参数，所以模型看不到，也改不了。
/// </summary>
public sealed class CurrentWorkspace(IHttpContextAccessor http, VisitorRegistry visitors, MainWorkspace? main = null)
{
    public const string VisitorHeader = "X-Visitor-Id";

    public Workspace Get()
    {
        // 有这个请求头，就只能是访客。编号不对或过期时报错，绝不改用 Albert 的那一份。
        if (http.HttpContext?.Request.Headers.TryGetValue(VisitorHeader, out var value) == true)
            return (Guid.TryParse(value, out var id) ? visitors.Find(id) : null)?.Workspace
                ?? throw new McpException("This visitor session does not exist or has expired.");

        return main?.Workspace ?? throw new McpException($"The {VisitorHeader} header is required.");
    }
}
