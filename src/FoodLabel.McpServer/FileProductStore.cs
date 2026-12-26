using FoodLabel.Content;

namespace FoodLabel.McpServer;

/// <summary>
/// 从本机文件夹读产品，格式和 data/products 相同。只给 eval 用。
/// 平常 Entries 是空的，所以 propose_change 一定会被拒绝，本机的内容不会混进 Contentful。
/// </summary>
/// <param name="allowProposals">
/// true：可以提建议，注入测试要走完整个流程。只在 Site:Public 时用：那时没有能写 Contentful 的 client，建议只在访客自己的内存里。
/// </param>
public sealed class FileProductStore(string folder, bool allowProposals = false) : IProductStore
{
    private readonly Lazy<ProductCatalog> _catalog = new(() =>
    {
        var files = ProductFileLoader.LoadFolder(folder);
        if (files.Count == 0) throw new InvalidDataException($"{folder} 里没有产品文件");
        // 按 ID 排序，和 Contentful 返回的顺序一样。
        return new ProductCatalog(
            files.Select(f => f.Product).OrderBy(p => p.Id, StringComparer.Ordinal).ToList(),
            files.SelectMany(f => f.Pages).OrderBy(p => p.Id, StringComparer.Ordinal).ToList(),
            files.SelectMany(f => f.Promos).OrderBy(p => p.Id, StringComparer.Ordinal).ToList(),
            allowProposals
                ? EntrySource.Load(folder).ToDictionary(e => e.Id, e => new PublishedEntry(e.Id, e.ContentTypeId, 1, e.Fields))
                : new Dictionary<string, PublishedEntry>());
    });

    public Task<ProductCatalog> GetCatalogAsync(CancellationToken cancellationToken) => Task.FromResult(_catalog.Value);
}
