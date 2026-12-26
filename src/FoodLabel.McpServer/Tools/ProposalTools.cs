using System.ComponentModel;
using FoodLabel.McpServer.Proposals;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace FoodLabel.McpServer.Tools;

/// <summary>agent 只能提建议和查状态。批准和写入不是工具，见 ApprovalEndpoints。</summary>
[McpServerToolType]
public sealed class ProposalTools(CurrentWorkspace workspace)
{
    [McpServerTool(Name = "propose_change", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Saves a proposed text change for a person to approve. Nothing is changed in the CMS. One call covers one field in one language. "
        + "Every proposal needs at least one official quote, copied word for word; proposals with quotes that cannot be found are refused. "
        + "Numbers, nutrition data and symbols cannot be changed this way: report those problems to a person.")]
    public async Task<Proposal> ProposeChange(
        [Description("Id of the product, page or promo entry, for example soup-01 or soup-01-page.")] string entryId,
        [Description("Text field to change, for example body, headline or frontClaims.")] string field,
        [Description("en-CA or fr-CA.")] string locale,
        [Description("The complete new text of the field, not only the changed part. For frontClaims, write one claim per line; an empty string removes all claims.")] string newValue,
        [Description("Short explanation for the person who approves.")] string reason,
        [Description("1 to 5 official quotes that support the change, copied exactly from the quote fields of check_label_rules or search_regulations.")] string[] quotes,
        CancellationToken cancellationToken)
    {
        try
        {
            return await workspace.ProposeAsync(p => p.ProposeAsync(entryId, field, locale, newValue, reason, quotes, cancellationToken));
        }
        catch (InvalidProposalException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "get_proposal", ReadOnly = true, OpenWorld = false)]
    [Description("Returns one proposal and its status: Pending, Applying, Approved (saved as a draft, not published), Rejected (note holds the reason, if the person gave one), Outdated (the content changed, propose again), Undoing or Undone.")]
    public Proposal GetProposal([Description("Id returned by propose_change.")] string proposalId) =>
        (Guid.TryParse(proposalId, out var id) ? workspace.Get().Proposals.Find(id) : null) ?? throw new McpException($"Proposal '{proposalId}' does not exist.");
}
