namespace FoodLabel.McpServer.Proposals;

public enum ProposalStatus
{
    /// <summary>等人批准。</summary>
    Pending,
    /// <summary>正在写入。如果一直停在这里，说明写入时断了，要到 Contentful 里看结果。</summary>
    Applying,
    /// <summary>已批准，已存为草稿，没有发布。</summary>
    Approved,
    Rejected,
    /// <summary>作废：内容已经被改过，或者提出它的那次运行没有完成。要重新提。</summary>
    Outdated,
    /// <summary>正在撤销。含义和 Applying 类似。</summary>
    Undoing,
    Undone
}

/// <summary>规范原文，由 server 逐字找到。条款号和网址也由 server 填，不用 agent 给的。</summary>
/// <param name="Version">官方编号和日期。以前存下的建议没有这一项。</param>
public sealed record ProposalCitation(string Reference, string Quote, string Url, string? Version = null);

/// <summary>
/// 一条修改建议：一个条目、一个字段、一种语言。提出以后，内容不能再改，只有状态会变。
/// 列表字段（frontClaims）写成文字，一行一项。
/// </summary>
/// <param name="PublishedRevision">提出建议时，这个条目发布过几次。</param>
/// <param name="Note">拒绝的原因，或者没有执行的原因。</param>
/// <param name="SavedVersion">server 最后一次写入后，Contentful 的版本号。</param>
/// <param name="ChangedFields">最后一次写入实际改动了哪些字段，由代码比较写入前后得出。</param>
public sealed record Proposal(
    Guid Id,
    string EntryId,
    string ContentType,
    string Field,
    string Locale,
    string OldValue,
    string NewValue,
    string Reason,
    IReadOnlyList<ProposalCitation> Citations,
    int PublishedRevision,
    DateTimeOffset CreatedAt,
    ProposalStatus Status = ProposalStatus.Pending,
    DateTimeOffset? DecidedAt = null,
    int? SavedVersion = null,
    IReadOnlyList<string>? ChangedFields = null,
    string? Note = null) : IRecord;
