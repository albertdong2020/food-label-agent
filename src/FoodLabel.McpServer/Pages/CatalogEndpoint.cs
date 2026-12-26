using System.Text.Json;
using FoodLabel.Content;
using FoodLabel.McpServer.Notices;
using FoodLabel.McpServer.Visitors;

namespace FoodLabel.McpServer.Pages;

public sealed record SampleNotice(string Id, string Title, string Text);

/// <param name="Current">现在的数值，字段名和变更相同。</param>
/// <param name="Ingredients">英语配料表的每一项。null：英法两份对不上，不能在这里改。</param>
public sealed record CatalogProduct(string Id, string Sku, string Name, ProductCategory Category, string Serving, FormulaChange Current, IReadOnlyList<string>? Ingredients);

/// <param name="Entries">条目的编号 → 给人看的名称。</param>
/// <param name="IsBackup">Contentful 读不到，这是保存的一份。</param>
/// <param name="HasSignIn">能不能登录，不能就不显示登录的链接。</param>
public sealed record PageCatalog(
    IReadOnlyList<CatalogProduct> Products, IReadOnlyList<Ingredient> Ingredients, IReadOnlyList<SampleNotice> Notices, IReadOnlyDictionary<string, string> Entries, bool IsBackup, bool HasSignIn);

/// <summary>页面要用的公开资料，只读，不用访客凭证。</summary>
public static class CatalogEndpoint
{
    public static void MapCatalog(this WebApplication app)
    {
        // 启动时就读，文件不对马上知道。
        var notices = JsonSerializer.Deserialize<List<SampleNotice>>(
            File.ReadAllText(app.Services.GetRequiredService<RepositoryFiles>().SampleNotices), ProductFileLoader.Options)!;

        var hasSignIn = app.Services.GetService<OwnerSessions>() is not null;
        app.MapGet("/api/catalog", (HttpContext http, IProductStore store, IngredientCatalog ingredients, ILogger<PageCatalog> logger) =>
            AnswerAsync(http, store, logger, catalog => Task.FromResult(Results.Ok(new PageCatalog(
                catalog.Products.OrderBy(p => p.Name.English, StringComparer.Ordinal).Select(ToCatalog).ToList(), ingredients.All, notices, Names(catalog), catalog.IsBackup, hasSignIn)))));
    }

    /// <summary>读产品内容，再回答。读不到就说明，不显示内部的错误。</summary>
    internal static async Task<IResult> AnswerAsync(HttpContext http, IProductStore store, ILogger logger, Func<ProductCatalog, Task<IResult>> answer)
    {
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            return await answer(await store.GetCatalogAsync(http.RequestAborted));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(ex, "读不到产品内容");
            return VisitorEndpoints.Problem("The product data cannot be read right now. Please try again in a few minutes.", StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static CatalogProduct ToCatalog(Product p) => new(p.Id, p.Sku, p.Name.English, p.Category, $"{p.ServingSizeValue:0.##} {p.ServingSizeUnit}",
        new(p.SaturatedFatGrams, p.TransFatGrams, p.SugarsGrams, p.SodiumMilligrams, p.UnroundedSodiumMilligrams, p.CalciumMilligrams),
        IngredientList.Split(p.Ingredients)?.Select(i => i.English).ToList());

    private static Dictionary<string, string> Names(ProductCatalog catalog)
    {
        var products = catalog.Products.ToDictionary(p => p.Id, p => p.Name.English);
        var names = products.ToDictionary(p => p.Key, p => $"Label of {p.Value}");
        foreach (var page in catalog.Pages) names[page.Id] = page.PageType == PageType.Recipe ? $"Recipe: {page.Title.English}" : $"Product page: {page.Title.English}";
        foreach (var promo in catalog.Promos)
        {
            var kind = promo.Channel switch { "newsletter" => "Newsletter", "social" => "Social media post", "store" => "Store text", _ => "Promotion" };
            names[promo.Id] = $"{kind}: {products.GetValueOrDefault(promo.Product, promo.Product)}";
        }
        return names;
    }
}
