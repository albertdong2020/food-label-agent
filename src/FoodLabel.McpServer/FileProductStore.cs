using FoodLabel.Content;

namespace FoodLabel.McpServer;

/// <summary>
/// 从本机文件夹读产品，格式和 data/products 相同。只给 eval 用。
/// Entries 是空的，所以在这种模式下 propose_change 一定会被拒绝，本机的内容不会混进 Contentful。
/// </summary>
public sealed class FileProductStore(string folder) : IProductStore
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
            new Dictionary<string, PublishedEntry>());
    });

    public Task<ProductCatalog> GetCatalogAsync(CancellationToken cancellationToken) => Task.FromResult(_catalog.Value);
}
