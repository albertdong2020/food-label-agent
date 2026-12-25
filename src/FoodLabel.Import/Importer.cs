using System.Text.Json.Nodes;
using FoodLabel.Content;

namespace FoodLabel.Import;

public enum Change { Create, Update, Unchanged }

public sealed record PlannedChange(string Collection, string Id, Change Change, JsonObject Body, JsonObject? Existing, string? ContentTypeId);

/// <param name="Problems">有任何一条就不能写入。</param>
/// <param name="ExtraEntries">space 里有、仓库里没有的条目。只报告，不删除。</param>
public sealed record ImportPlan(
    string SpaceName, IReadOnlyList<PlannedChange> Changes, IReadOnlyList<string> Problems, IReadOnlyList<string> ExtraEntries)
{
    public int Count(string collection, Change change) => Changes.Count(c => c.Collection == collection && c.Change == change);

    public bool NothingToDo => Changes.All(c => c.Change == Change.Unchanged);
}

public sealed class Importer(ContentfulClient client, IReadOnlyList<EntryToImport> entries)
{
    public const string ContentTypes = "content_types";
    public const string Entries = "entries";

    /// <summary>比较仓库和 Contentful，只读取，不写入。</summary>
    public async Task<ImportPlan> PlanAsync()
    {
        var spaceName = await client.GetSpaceNameAsync();
        var locales = await client.GetAllAsync("locales");
        var existingTypes = (await client.GetAllAsync(ContentTypes)).ToDictionary(Id);
        var existingEntries = (await client.GetAllAsync(Entries)).ToDictionary(Id);

        List<PlannedChange> changes =
        [
            .. ContentModel.All.Select(t => Compare(ContentTypes, t.Id, ContentModel.ToJson(t), existingTypes.GetValueOrDefault(t.Id), null)),
            .. entries.Select(e => Compare(Entries, e.Id, new JsonObject { ["fields"] = e.Fields.DeepClone() }, existingEntries.GetValueOrDefault(e.Id), e.ContentTypeId))
        ];

        return new ImportPlan(spaceName, changes, FindProblems(locales, existingTypes.Keys, existingEntries),
            existingEntries.Keys.Except(entries.Select(e => e.Id)).Order(StringComparer.Ordinal).ToList());
    }

    public async Task ApplyAsync(ImportPlan plan, Action<PlannedChange>? onSaved = null)
    {
        if (plan.Problems.Count > 0) throw new InvalidOperationException("还有问题没解决，不能写入");

        // plan.Changes 的顺序就是写入顺序：content type、产品、页面、宣传文案。
        foreach (var change in plan.Changes.Where(c => c.Change != Change.Unchanged))
        {
            await client.SaveAndPublishAsync(change.Collection, change.Id, change.Body, change.Existing, change.ContentTypeId);
            onSaved?.Invoke(change);
        }
    }

    private List<string> FindProblems(
        IReadOnlyList<JsonObject> locales, IEnumerable<string> existingTypes, IReadOnlyDictionary<string, JsonObject> existingEntries)
    {
        List<string> problems = [];

        var english = locales.FirstOrDefault(l => (string?)l["code"] == ContentModel.English);
        if (english is null || (bool?)english["default"] != true) problems.Add($"默认语言必须是 {ContentModel.English}");

        var french = locales.FirstOrDefault(l => (string?)l["code"] == ContentModel.French);
        if (french is null) problems.Add($"缺少语言 {ContentModel.French}");
        else if (french["fallbackCode"] is not null)
            problems.Add($"{ContentModel.French} 设置了 fallback。请改成没有 fallback，否则缺法语时会显示英语，漏译就查不出来");

        // token 能进账号下所有的 space，这一步防止填错 Space ID，写进别的项目。
        var foreign = existingTypes.Except(ContentModel.All.Select(t => t.Id)).ToList();
        if (foreign.Count > 0) problems.Add($"space 里有别的 content type：{string.Join(", ", foreign)}。请确认 Space ID，或者换一个空的 space");

        foreach (var entry in entries)
            if (existingEntries.GetValueOrDefault(entry.Id) is { } existing
                && (string?)existing["sys"]!["contentType"]!["sys"]!["id"] != entry.ContentTypeId)
                problems.Add($"{entry.Id} 已经存在，但 content type 不同");

        return problems;
    }

    private static PlannedChange Compare(string collection, string id, JsonObject wanted, JsonObject? existing, string? contentTypeId)
    {
        var change = existing is null ? Change.Create
            : ContentfulClient.IsPublished(existing) && Same(wanted, existing) ? Change.Unchanged
            : Change.Update;
        return new PlannedChange(collection, id, change, wanted, existing, contentTypeId);
    }

    /// <summary>只比较我们会写的那几项；sys 这类由 Contentful 管理的不比较。</summary>
    private static bool Same(JsonObject wanted, JsonObject existing) =>
        wanted.All(p => JsonNode.DeepEquals(Simplify(p.Value), Simplify(existing[p.Key])));

    // Contentful 返回时会补上默认值，例如 "disabled": false、空的 validations，有时也会省略空列表。
    // 比较前去掉字段定义里的默认值，免得每次都以为有变化。
    private static readonly string[] DefaultFlags = ["disabled", "omitted", "localized", "required"];

    private static JsonNode? Simplify(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                var result = new JsonObject();
                foreach (var (key, value) in o)
                {
                    if (value is null || DefaultFlags.Contains(key) && value is JsonValue v && v.TryGetValue<bool>(out var flag) && !flag) continue;
                    var simple = Simplify(value);
                    if (simple is not (null or JsonArray { Count: 0 } or JsonObject { Count: 0 })) result[key] = simple;
                }
                return result;
            case JsonArray a:
                return new JsonArray(a.Select(Simplify).ToArray());
            default:
                return node?.DeepClone();
        }
    }

    private static string Id(JsonObject resource) => (string)resource["sys"]!["id"]!;
}
