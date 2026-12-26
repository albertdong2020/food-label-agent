using System.ComponentModel;
using FoodLabel.McpServer.Notices;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace FoodLabel.McpServer.Tools;

/// <summary>读变更通知时用，只读。</summary>
[McpServerToolType]
public sealed class NoticeTools(IProductStore store, IngredientCatalog ingredients)
{
    public const int MaxLength = 1500;

    [McpServerTool(Name = "check_notice", ReadOnly = true, OpenWorld = false)]
    [Description("Checks, in code, what was read from a formula change notice and returns a form for a person to confirm. "
        + "Items that cannot be verified word for word against the notice and the current product data are left empty with a reason. Nothing is saved or started.")]
    public async Task<NoticeForm> CheckNotice(
        [Description("The complete text of the notice.")] string notice,
        [Description("What was read from it. Every quote must be copied word for word.")] NoticeReading reading,
        CancellationToken cancellationToken) =>
        notice.Length > MaxLength ? throw new McpException($"A notice can have at most {MaxLength} characters.")
            : NoticeChecker.Check(notice, reading, (await store.GetCatalogAsync(cancellationToken)).Products, ingredients.All);
}
