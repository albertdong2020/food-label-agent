namespace FoodLabel.McpServer.CompanyRules;

public enum CompanyRuleStatus { Pending, Approved, Rejected, Disabled }

/// <summary>规定用在哪种语言的文案上。</summary>
public enum RuleLanguage { English, French, Both }

/// <summary>一条公司自己的写作规定，例如"法语文案用 vous"。内容不能改，要改就停用再加一条。</summary>
/// <param name="ProposalId">候选来自哪条被拒绝的建议；人直接写的是 null。</param>
/// <param name="Quote">拒绝原因里的原话，确认时给人对照。</param>
/// <param name="Note">完整的拒绝原因。</param>
public sealed record CompanyRule(
    Guid Id, RuleLanguage Language, string Text, Guid? ProposalId, string? Quote, string? Note,
    DateTimeOffset CreatedAt, CompanyRuleStatus Status = CompanyRuleStatus.Pending, DateTimeOffset? DecidedAt = null) : IRecord;

/// <summary>给 agent 看的，只有已确认的规定。</summary>
public sealed record ApprovedRule(Guid Id, RuleLanguage Language, string Text);
