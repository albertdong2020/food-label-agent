using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoodLabel.McpServer.Proposals;

namespace FoodLabel.McpServer.CompanyRules;

/// <summary>规定不合格，文字会返回给调用的人。</summary>
public sealed class InvalidRuleException(string message) : Exception(message);

/// <param name="Rule">null 表示没有这条规定。</param>
/// <param name="Problem">没有执行的原因；null 表示已经执行。</param>
public sealed record RuleDecision(CompanyRule? Rule, string? Problem = null);

/// <summary>公司规定。agent 只能提候选，人确认后才会用到以后的草稿。</summary>
public sealed class CompanyRuleService
{
    private const int MaxTextLength = 200;
    private const int MaxActive = 20;
    private const int MinQuoteLength = 4;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Lock _lock = new();
    private readonly string _folder;
    private readonly ProposalService _proposals;
    private readonly TimeProvider _time;
    private readonly ILogger<CompanyRuleService> _logger;
    private readonly ConcurrentDictionary<Guid, CompanyRule> _all;

    public CompanyRuleService(string folder, ProposalService proposals, TimeProvider time, ILogger<CompanyRuleService> logger)
    {
        (_folder, _proposals, _time, _logger) = (Directory.CreateDirectory(folder).FullName, proposals, time, logger);
        _all = new(Directory.GetFiles(_folder, "*.json")
            .Select(f => JsonSerializer.Deserialize<CompanyRule>(File.ReadAllText(f), Options)!).ToDictionary(r => r.Id));
    }

    public IReadOnlyList<CompanyRule> All => _all.Values.OrderBy(r => r.CreatedAt).ToList();

    public IReadOnlyList<ApprovedRule> Approved =>
        All.Where(r => r.Status == CompanyRuleStatus.Approved).Select(r => new ApprovedRule(r.Id, r.Language, r.Text)).ToList();

    /// <summary>agent 提候选。来源只能是人写的拒绝原因，所以产品文字里藏的指令进不来。</summary>
    public CompanyRule Suggest(Guid proposalId, string quote, RuleLanguage language, string text)
    {
        if (_proposals.Find(proposalId) is not { Status: ProposalStatus.Rejected, Note: { } note })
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
            return Save(new CompanyRule(Guid.NewGuid(), language, text, proposalId, quote, note, _time.GetUtcNow()));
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
                : new(Save(new CompanyRule(Guid.NewGuid(), language, text, null, null, null, _time.GetUtcNow(), CompanyRuleStatus.Approved, _time.GetUtcNow())));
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
            if (!_all.TryGetValue(id, out var rule)) return new(null, "This rule does not exist");
            if (rule.Status != required) return new(rule, $"The status is {rule.Status}. This is only possible when it is {required}");
            if (next == CompanyRuleStatus.Approved && Count(CompanyRuleStatus.Approved) >= MaxActive) return new(rule, TooMany);
            return new(Save(rule with { Status = next, DecidedAt = _time.GetUtcNow() }));
        }
    }

    private int Count(CompanyRuleStatus status) => _all.Values.Count(r => r.Status == status);

    private static string Validate(string text)
    {
        text = text.Trim();
        if (text.Length is 0 or > MaxTextLength) throw new InvalidRuleException($"text must have 1 to {MaxTextLength} characters.");
        return text.Any(char.IsControl) ? throw new InvalidRuleException("text must be a single line.") : text;
    }

    private CompanyRule Save(CompanyRule rule)
    {
        // 和 ProposalFiles 一样：先写临时文件再改名，中途断电不会留下半个文件。
        var path = Path.Combine(_folder, $"{rule.Id}.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(rule, Options));
        File.Move(path + ".tmp", path, overwrite: true);
        _logger.LogInformation("公司规定 {Id}（{Language}）：{Status}", rule.Id, rule.Language, rule.Status);
        return _all[rule.Id] = rule;
    }
}
