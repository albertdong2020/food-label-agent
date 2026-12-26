using FoodLabel.McpServer.Proposals;

namespace FoodLabel.McpServer.CompanyRules;

/// <summary>规定不合格，文字会返回给调用的人。</summary>
public sealed class InvalidRuleException(string message) : Exception(message);

/// <param name="Rule">null 表示没有这条规定。</param>
/// <param name="Problem">没有执行的原因；null 表示已经执行。</param>
public sealed record RuleDecision(CompanyRule? Rule, string? Problem = null);

/// <summary>公司规定。agent 只能提候选，人确认后才会用到以后的草稿。</summary>
public sealed class CompanyRuleService(
    MemoryRecords<CompanyRule> rules, ProposalService proposals, TimeProvider time, ILogger<CompanyRuleService> logger)
{
    private const int MaxTextLength = 200;
    private const int MaxActive = 20;
    private const int MinQuoteLength = 4;

    private readonly Lock _lock = new();

    public IReadOnlyList<CompanyRule> All => rules.All;

    public IReadOnlyList<ApprovedRule> Approved =>
        All.Where(r => r.Status == CompanyRuleStatus.Approved).Select(r => new ApprovedRule(r.Id, r.Language, r.Text)).ToList();

    /// <summary>agent 提候选。来源只能是人写的拒绝原因，所以产品文字里藏的指令进不来。</summary>
    public CompanyRule Suggest(Guid proposalId, string quote, RuleLanguage language, string text)
    {
        if (proposals.Find(proposalId) is not { Status: ProposalStatus.Rejected, Note: { } note })
            throw new InvalidRuleException("A rule can only come from a proposal that a person rejected with a reason.");
        quote = quote.Trim();
        if (quote.Length < MinQuoteLength || !note.Contains(quote, StringComparison.Ordinal))
            throw new InvalidRuleException($"quote must be copied word for word from the reason the person gave, at least {MinQuoteLength} characters.");

        text = Validate(text);
        lock (_lock)
        {
            // 同样的规定不管是等确认、已确认，还是人已经拒绝过、停用过，都不再问一次。
            if (All.FirstOrDefault(r => r.Language == language && r.Text == text) is { } same) return same;
            if (Count(CompanyRuleStatus.Pending) >= MaxActive) throw new InvalidRuleException($"{MaxActive} rules are already waiting for a person.");
            return Save(new CompanyRule(Guid.NewGuid(), language, text, proposalId, quote, note, time.GetUtcNow()));
        }
    }

    /// <summary>人直接写的，马上生效。只有带批准密钥的接口能调用。</summary>
    public RuleDecision Add(RuleLanguage language, string text)
    {
        text = Validate(text);
        lock (_lock)
        {
            if (All.FirstOrDefault(r => r.Status == CompanyRuleStatus.Approved && r.Language == language && r.Text == text) is { } same) return new(same, "This rule already exists");
            return Count(CompanyRuleStatus.Approved) >= MaxActive
                ? new(null, TooMany)
                : new(Save(new CompanyRule(Guid.NewGuid(), language, text, null, null, null, time.GetUtcNow(), CompanyRuleStatus.Approved, time.GetUtcNow())));
        }
    }

    public RuleDecision Approve(Guid id) => Decide(id, CompanyRuleStatus.Pending, CompanyRuleStatus.Approved);

    public RuleDecision Reject(Guid id) => Decide(id, CompanyRuleStatus.Pending, CompanyRuleStatus.Rejected);

    public RuleDecision Disable(Guid id) => Decide(id, CompanyRuleStatus.Approved, CompanyRuleStatus.Disabled);

    private static string TooMany => $"There are already {MaxActive} rules. Disable one first";

    private RuleDecision Decide(Guid id, CompanyRuleStatus required, CompanyRuleStatus next)
    {
        lock (_lock)
        {
            if (rules.Find(id) is not { } rule) return new(null, "This rule does not exist");
            if (rule.Status != required) return new(rule, $"The status is {rule.Status}. This is only possible when it is {required}");
            if (next == CompanyRuleStatus.Approved && Count(CompanyRuleStatus.Approved) >= MaxActive) return new(rule, TooMany);
            return new(Save(rule with { Status = next, DecidedAt = time.GetUtcNow() }));
        }
    }

    private int Count(CompanyRuleStatus status) => rules.All.Count(r => r.Status == status);

    private static string Validate(string text)
    {
        text = text.Trim();
        if (text.Length is 0 or > MaxTextLength) throw new InvalidRuleException($"text must have 1 to {MaxTextLength} characters.");
        return text.Any(char.IsControl) ? throw new InvalidRuleException("text must be a single line.") : text;
    }

    private CompanyRule Save(CompanyRule rule)
    {
        rules.Save(rule);
        logger.LogInformation("公司规定 {Id}（{Language}）：{Status}", rule.Id, rule.Language, rule.Status);
        return rule;
    }
}
