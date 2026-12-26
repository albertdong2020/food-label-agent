using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Visitors;

namespace FoodLabel.McpServer.Pages;

/// <summary>一个产品，和提到它的全部页面和文案。</summary>
public sealed record ProductContent(Product Product, IReadOnlyList<Page> Pages, IReadOnlyList<PromoCopy> Promos);

/// <param name="Published">Contentful 里已发布的内容。</param>
/// <param name="Yours">同样的内容，加上这位访客批准的草稿。null：没有批准过这里的文字。</param>
public sealed record ProductView(ProductContent Published, ProductContent? Yours, bool IsBackup);

/// <summary>产品页的内容。不用模型。没有访客凭证也能看，只是看不到批准后的样子。</summary>
public static class ProductEndpoint
{
    public static void MapProducts(this WebApplication app) =>
        app.MapGet("/api/products/{id}", (string id, HttpContext http, IProductStore store, VisitorRegistry visitors, ILogger<ProductView> logger) =>
            CatalogEndpoint.AnswerAsync(http, store, logger, async catalog =>
            {
                if (catalog.Products.FirstOrDefault(p => p.Id == id) is not { } product)
                    return VisitorEndpoints.Problem("This product does not exist.", StatusCodes.Status404NotFound);

                var published = new ProductContent(product, catalog.Pages.Where(p => p.Products.Contains(id)).ToList(), catalog.Promos.Where(p => p.Product == id).ToList());
                var yours = visitors.Authenticate(http.Request.Cookies[VisitorEndpoints.CookieName]) is { } visitor
                    ? await WithApprovedAsync(published, visitor.Workspace.Proposals) : null;
                return Results.Ok(new ProductView(published, yours, catalog.IsBackup));
            }));

    private static async Task<ProductContent?> WithApprovedAsync(ProductContent published, ProposalService proposals)
    {
        var approved = proposals.All.Where(p => p.Status == ProposalStatus.Approved).Select(p => p.EntryId).ToHashSet();
        List<string> ids = [published.Product.Id, .. published.Pages.Select(p => p.Id), .. published.Promos.Select(p => p.Id)];
        List<JsonObject> drafts = [];
        foreach (var id in ids.Where(approved.Contains)) drafts.Add(await proposals.ReadEntryAsync(id));
        if (drafts.Count == 0) return null;

        var product = ContentfulProductStore.Read<Product>(drafts, ContentModel.Product).SingleOrDefault();
        var pages = ContentfulProductStore.Read<Page>(drafts, ContentModel.Page).ToDictionary(p => p.Id);
        var promos = ContentfulProductStore.Read<PromoCopy>(drafts, ContentModel.PromoCopy).ToDictionary(p => p.Id);
        return new(product ?? published.Product,
            published.Pages.Select(p => pages.GetValueOrDefault(p.Id, p)).ToList(), published.Promos.Select(p => promos.GetValueOrDefault(p.Id, p)).ToList());
    }
}
