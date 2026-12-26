using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using Microsoft.Extensions.Options;

namespace FoodLabel.McpServer;

/// <param name="Revision">发布过几次。管理 API 里对应的字段叫 publishedCounter。</param>
public sealed record PublishedEntry(string Id, string ContentType, int Revision, JsonObject Fields);

/// <param name="Entries">同样的内容，但保留 Contentful 的格式，提出修改建议时使用。</param>
/// <param name="IsBackup">true：Contentful 读不到，这是随程序带上的一份。页面要说明。</param>
public sealed record ProductCatalog(
    IReadOnlyList<Product> Products, IReadOnlyList<Page> Pages, IReadOnlyList<PromoCopy> Promos, IReadOnlyDictionary<string, PublishedEntry> Entries, bool IsBackup = false);

public interface IProductStore
{
    Task<ProductCatalog> GetCatalogAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 从 Contentful 的 Content Delivery API 读已发布的内容。
/// 免费版每月只有 10 万次调用，用完就停，所以整批读取并缓存几分钟。
/// </summary>
/// <param name="backup">Contentful 读不到时用的一份。只给线上的访客用：Albert 的建议要写真正的 Contentful，不能用旧的内容。</param>
public sealed class ContentfulProductStore(
    HttpClient http, IOptions<ContentfulOptions> options, TimeProvider time, ILogger<ContentfulProductStore> logger, IProductStore? backup = null) : IProductStore
{
    private const int PageSize = 200;
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5), RetryAfter = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private (ProductCatalog Catalog, DateTimeOffset Expires)? _cached;

    public async Task<ProductCatalog> GetCatalogAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_cached is { } cached && time.GetUtcNow() < cached.Expires) return cached.Catalog;

            List<JsonObject> entries;
            try
            {
                entries = await LoadEntriesAsync(cancellationToken);
            }
            catch (Exception ex) when (backup is not null && !cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // 先用上次读到的，没有才用带上的那份。一分钟后再试，不是每个请求都去等。
                logger.LogError(ex, "读不到 Contentful，改用{Source}", _cached is null ? "随程序带上的内容" : "上次读到的内容");
                var old = _cached?.Catalog ?? await backup.GetCatalogAsync(cancellationToken) with { IsBackup = true };
                _cached = (old, time.GetUtcNow() + RetryAfter);
                return old;
            }
            var catalog = new ProductCatalog(
                Read<Product>(entries, ContentModel.Product), Read<Page>(entries, ContentModel.Page), Read<PromoCopy>(entries, ContentModel.PromoCopy),
                entries.Select(ToPublishedEntry).ToDictionary(e => e.Id));
            _cached = (catalog, time.GetUtcNow() + CacheTime);
            return catalog;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<JsonObject>> LoadEntriesAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        List<JsonObject> entries = [];
        while (true)
        {
            // locale=* 一次拿到两种语言；不指定的话只有默认语言。
            var url = $"https://cdn.contentful.com/spaces/{Uri.EscapeDataString(o.SpaceId)}/environments/{Uri.EscapeDataString(o.Environment)}/entries"
                + $"?locale=*&order=sys.id&limit={PageSize}&skip={entries.Count}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.DeliveryToken);

            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Contentful 返回 {(int)response.StatusCode}", null, response.StatusCode);

            var page = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!;
            var items = page["items"]!.AsArray();
            entries.AddRange(items.Select(i => i!.AsObject()));
            if (items.Count == 0 || entries.Count >= (int)page["total"]!) return entries;
        }
    }

    private static PublishedEntry ToPublishedEntry(JsonObject entry)
    {
        var sys = entry["sys"]!;
        return new PublishedEntry((string)sys["id"]!, (string)sys["contentType"]!["sys"]!["id"]!, (int)sys["revision"]!, entry["fields"]!.AsObject());
    }

    /// <param name="entries">Contentful 的格式。访客的草稿也是这个格式。</param>
    internal static List<T> Read<T>(IEnumerable<JsonObject> entries, ContentTypeDefinition type) =>
        entries.Where(e => (string?)e["sys"]!["contentType"]!["sys"]!["id"] == type.Id)
            .Select(e => ToRepositoryFormat(e, type).Deserialize<T>(ProductFileLoader.Options)!).ToList();

    /// <summary>把 Contentful 的格式变回 data/products 的格式，再用同样严格的方式读取。导入时的反向操作。</summary>
    private static JsonObject ToRepositoryFormat(JsonObject entry, ContentTypeDefinition type)
    {
        var id = (string)entry["sys"]!["id"]!;
        var result = new JsonObject { ["id"] = id };
        foreach (var field in type.Fields)
        {
            var byLocale = entry["fields"]?[field.Id];
            result[field.Id] = field.Localized
                ? new JsonObject { [ContentModel.English] = Value(ContentModel.English), [ContentModel.French] = Value(ContentModel.French) }
                : Value(ContentModel.English);

            JsonNode Value(string locale) => byLocale?[locale] switch
            {
                { } value => FromContentfulValue(value, field.Kind),
                // 选填字段没填就是"没有"，例如没有过敏原、没有标志。
                null when !field.Required => field.Kind == FieldKind.SymbolList ? new JsonArray() : JsonValue.Create(""),
                null => throw new InvalidDataException($"{id} 缺少 {field.Id}（{locale}）")
            };
        }
        return result;
    }

    private static JsonNode FromContentfulValue(JsonNode value, FieldKind kind) => kind switch
    {
        FieldKind.EntryLink => (string)value["sys"]!["id"]!,
        FieldKind.EntryLinkList => new JsonArray(value.AsArray().Select(v => (JsonNode)(string)v!["sys"]!["id"]!).ToArray()),
        _ => value.DeepClone()
    };
}
