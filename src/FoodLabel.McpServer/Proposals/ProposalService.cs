using System.Net;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.Retrieval;
using FoodLabel.Rules;

namespace FoodLabel.McpServer.Proposals;

/// <summary>建议不合格，文字会返回给 agent，让它知道怎么改。</summary>
public sealed class InvalidProposalException(string message) : Exception(message);

/// <param name="Proposal">null 表示没有这条建议。</param>
/// <param name="Problem">没有执行的原因；null 表示已经执行。</param>
public sealed record Decision(Proposal? Proposal, string? Problem = null);

/// <summary>整个 server 里唯一写入内容的地方，而且只在人批准或撤销时才写。写到哪里由 entries 决定：Contentful，或者访客自己的副本。</summary>
public sealed class ProposalService(
    IEntryStore entries, MemoryRecords<Proposal> proposals, IProductStore store, RegulationLibrary library, SourceVersions versions, TimeProvider time, ILogger<ProposalService> logger)
{
    private const int MinQuoteLength = 20;
    private const int MaxQuotes = 5;
    private const int MaxReasonLength = 1000;

    // 一次只处理一个，避免同一条建议被同时批准两次。
    private readonly SemaphoreSlim _lock = new(1, 1);

    public IReadOnlyList<Proposal> All => proposals.All;

    public Proposal? Find(Guid id) => proposals.Find(id);

    /// <summary>一个条目现在的草稿，包含批准过的修改。</summary>
    public Task<JsonObject> ReadEntryAsync(string id) => entries.GetAsync(id);

    /// <summary>只存下建议，不碰 Contentful。</summary>
    public async Task<Proposal> ProposeAsync(
        string entryId, string field, string locale, string newValue, string reason, IReadOnlyList<string> quotes, CancellationToken cancellationToken)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken);
        var entry = catalog.Entries.GetValueOrDefault(entryId)
            ?? throw new InvalidProposalException($"Entry '{entryId}' does not exist. Use the ids from get_product_content.");

        var editable = EditableField.For(entry.ContentType);
        var target = editable.FirstOrDefault(f => f.Definition.Id == field)
            ?? throw new InvalidProposalException(
                $"'{field}' cannot be changed. Only these text fields of a {entry.ContentType} can: {string.Join(", ", editable.Select(f => f.Definition.Id))}.");
        if (locale is not (ContentModel.English or ContentModel.French))
            throw new InvalidProposalException($"locale must be {ContentModel.English} or {ContentModel.French}.");

        var text = target.Normalize(newValue);
        var old = target.Read(entry.Fields, locale);
        if (target.FindProblem(text) is { } problem) throw new InvalidProposalException(problem);
        if (text == old) throw new InvalidProposalException("The new value is the same as the current value.");
        if (Links.FindNew(old, text) is { } link) throw new InvalidProposalException($"The new value contains a link that the current value does not have: {link}");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > MaxReasonLength)
            throw new InvalidProposalException($"reason is required and can have at most {MaxReasonLength} characters.");
        if (quotes.Count is 0 or > MaxQuotes)
            throw new InvalidProposalException($"Give 1 to {MaxQuotes} quotes. Without an official quote, report the problem to a person instead.");
        var citations = quotes.Select(FindQuote).ToList();

        await _lock.WaitAsync(cancellationToken);
        try
        {
            // agent 重试时返回原来那条，不重复建立。
            var same = proposals.All.FirstOrDefault(p => p.Status == ProposalStatus.Pending && p.PublishedRevision == entry.Revision
                && (p.EntryId, p.Field, p.Locale, p.NewValue) == (entryId, field, locale, text));
            return same ?? proposals.Save(new Proposal(
                Guid.NewGuid(), entryId, entry.ContentType, field, locale, old, text, reason.Trim(), citations, entry.Revision, time.GetUtcNow()));
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<Decision> ApproveAsync(Guid id) => DecideAsync(id, ProposalStatus.Pending, async proposal =>
    {
        var entry = await entries.GetAsync(proposal.EntryId);
        if (FindOutsideChange(entry, proposal, proposal.OldValue) is { } problem)
            return new Decision(Save(proposal, ProposalStatus.Outdated, problem), problem);

        return await WriteAsync(entry, proposal, proposal.NewValue, ProposalStatus.Applying, ProposalStatus.Approved, ProposalStatus.Outdated);
    });

    public Task<Decision> RejectAsync(Guid id, string? reason = null) => DecideAsync(id, ProposalStatus.Pending, proposal =>
        Task.FromResult(new Decision(Save(proposal, ProposalStatus.Rejected, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()))));

    /// <summary>提出它的那次运行没有完成，作废。已经处理过的不动。</summary>
    public Task<Decision> CancelAsync(Guid id, string note) => DecideAsync(id, ProposalStatus.Pending, proposal =>
        Task.FromResult(new Decision(Save(proposal, ProposalStatus.Outdated, note))));

    /// <summary>把草稿恢复成原来的文字。发布以后不能用这个撤销，要重新提建议。</summary>
    public Task<Decision> UndoAsync(Guid id) => DecideAsync(id, ProposalStatus.Approved, async proposal =>
    {
        var entry = await entries.GetAsync(proposal.EntryId);
        if (Version(entry) != LastSavedVersion(proposal.EntryId))
            return new Decision(proposal, "This entry was changed or published after the draft was saved, so it cannot be undone automatically");
        if (FindOutsideChange(entry, proposal, proposal.NewValue) is { } problem) return new Decision(proposal, problem);

        return await WriteAsync(entry, proposal, proposal.OldValue, ProposalStatus.Undoing, ProposalStatus.Undone, ProposalStatus.Approved);
    });

    private async Task<Decision> DecideAsync(Guid id, ProposalStatus required, Func<Proposal, Task<Decision>> action)
    {
        await _lock.WaitAsync();
        try
        {
            if (proposals.Find(id) is not { } proposal) return new Decision(null, "This proposal does not exist");
            if (proposal.Status != required) return new Decision(proposal, $"The status is {proposal.Status}. This is only possible when it is {required}");
            return await action(proposal);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <param name="onConflict">Contentful 因为版本不对而拒绝时的状态。</param>
    private async Task<Decision> WriteAsync(
        JsonObject entry, Proposal proposal, string text, ProposalStatus working, ProposalStatus done, ProposalStatus onConflict)
    {
        var before = entry["fields"]!.AsObject();
        var after = EditableField.For(proposal.ContentType).Single(f => f.Definition.Id == proposal.Field).Write(before, proposal.Locale, text);

        // 写入前先记下状态。万一中途断了，这条建议不会再被批准一次。
        Save(proposal, working);
        try
        {
            var saved = await entries.SaveDraftAsync(entry, after);
            return new Decision(Save(proposal with
            {
                SavedVersion = Version(saved),
                ChangedFields = Differences(before, saved["fields"]!.AsObject())
            }, done));
        }
        catch (ContentfulException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            const string problem = "Someone changed the content at the same moment, so Contentful refused the draft";
            return new Decision(Save(proposal, onConflict, problem), problem);
        }
        catch (ContentfulException ex) when ((int)ex.StatusCode < 500)
        {
            // Contentful 明确拒绝，确定没有写入，可以解决问题后再试。
            proposals.Save(proposal);
            throw;
        }
        // 其他错误（断线、超时、5xx）不知道有没有写入，状态停在 Applying 或 Undoing，由人到 Contentful 里看。
    }

    /// <summary>除了 server 自己的草稿，有没有别人改过；没有就返回 null。</summary>
    private string? FindOutsideChange(JsonObject entry, Proposal proposal, string expectedText)
    {
        var sys = entry["sys"]!;
        if ((string?)sys["contentType"]!["sys"]!["id"] != proposal.ContentType) return "The content type does not match";
        if ((int?)sys["publishedCounter"] != proposal.PublishedRevision) return "This entry was published again after the proposal was made";
        if (!ContentfulClient.IsPublished(entry) && Version(entry) != LastSavedVersion(proposal.EntryId)) return "This entry has an unpublished draft from someone else";

        var field = EditableField.For(proposal.ContentType).Single(f => f.Definition.Id == proposal.Field);
        return field.Read(entry["fields"]!.AsObject(), proposal.Locale) == expectedText ? null : "The text of this field has changed";
    }

    private int? LastSavedVersion(string entryId) => proposals.All.Where(p => p.EntryId == entryId).Max(p => p.SavedVersion);

    private ProposalCitation FindQuote(string quote)
    {
        var text = quote.Trim();
        if (text.Length < MinQuoteLength) throw new InvalidProposalException($"Each quote must have at least {MinQuoteLength} characters.");

        // 先找规则代码引用的原文，再找规范段落。都是逐字比较。
        if (Citations.All().FirstOrDefault(c => c.Quote.Contains(text, StringComparison.Ordinal)) is { } rule)
            return new ProposalCitation(rule.Reference, text, rule.Url, versions.Find(rule.Reference)?.Summary);
        if (library.Passages.FirstOrDefault(p => p.Text.Contains(text, StringComparison.Ordinal)) is { } passage)
            return new ProposalCitation(passage.Reference, text, passage.Url, versions.Find(passage.Reference)?.Summary);
        throw new InvalidProposalException(
            $"This quote was not found word for word in the official sources: \"{(text.Length > 100 ? text[..100] + "…" : text)}\". Copy it exactly from search_regulations or check_label_rules.");
    }

    private Proposal Save(Proposal proposal, ProposalStatus status, string? note = null)
    {
        logger.LogInformation("建议 {Id}（{Entry}.{Field}，{Locale}）：{Status}", proposal.Id, proposal.EntryId, proposal.Field, proposal.Locale, status);
        return proposals.Save(proposal with { Status = status, DecidedAt = time.GetUtcNow(), Note = note });
    }

    private static int Version(JsonObject entry) => (int)entry["sys"]!["version"]!;

    private static List<string> Differences(JsonObject before, JsonObject after) =>
        (from field in before.Select(f => f.Key).Union(after.Select(f => f.Key))
         from locale in Locales(before, field).Union(Locales(after, field))
         where !JsonNode.DeepEquals(before[field]?[locale], after[field]?[locale])
         select $"{field} ({locale})").ToList();

    private static IEnumerable<string> Locales(JsonObject fields, string field) => (fields[field] as JsonObject)?.Select(l => l.Key) ?? [];
}
