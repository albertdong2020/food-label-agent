using System.Net;
using System.Text.Json.Nodes;
using FoodLabel.Content;
using FoodLabel.McpServer.Proposals;

namespace FoodLabel.McpServer.Visitors;

/// <summary>
/// 一位访客自己的草稿，只在内存里。第一次读某个条目时，从已发布的内容复制一份；拿不到能写 Contentful 的 client。
/// 格式和版本号的规则都照 Contentful，这样 ProposalService 的检查对访客和 Albert 完全相同。
/// </summary>
public sealed class VisitorEntryStore(IProductStore store) : IEntryStore
{
    private readonly Dictionary<string, JsonObject> _entries = [];

    public async Task<JsonObject> GetAsync(string id)
    {
        if (Saved(id) is { } saved) return saved;

        var published = (await store.GetCatalogAsync(CancellationToken.None)).Entries.GetValueOrDefault(id)
            ?? throw new ContentfulException(HttpStatusCode.NotFound, id);
        return new JsonObject
        {
            ["sys"] = new JsonObject
            {
                ["id"] = id, ["version"] = 2, ["publishedVersion"] = 1, ["publishedCounter"] = published.Revision,
                ["contentType"] = new JsonObject { ["sys"] = new JsonObject { ["id"] = published.ContentType } }
            },
            ["fields"] = published.Fields.DeepClone()
        };
    }

    public Task<JsonObject> SaveDraftAsync(JsonObject existing, JsonObject fields)
    {
        var id = (string)existing["sys"]!["id"]!;
        lock (_entries)
        {
            if (_entries.TryGetValue(id, out var current) && (int)current["sys"]!["version"]! != (int)existing["sys"]!["version"]!)
                throw new ContentfulException(HttpStatusCode.Conflict, id);

            var saved = existing.DeepClone().AsObject();
            saved["sys"]!["version"] = (int)saved["sys"]!["version"]! + 1;
            saved["fields"] = fields.DeepClone();
            _entries[id] = saved;
            return Task.FromResult(saved.DeepClone().AsObject());
        }
    }

    private JsonObject? Saved(string id)
    {
        lock (_entries) return _entries.GetValueOrDefault(id)?.DeepClone().AsObject();
    }
}
