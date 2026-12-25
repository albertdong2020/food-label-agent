using System.Text.Json.Nodes;
using FoodLabel.Content;

namespace FoodLabel.Import;

public sealed record EntryToImport(string Id, string ContentTypeId, JsonObject Fields);

/// <summary>把 data/products 的 JSON 变成 Contentful 的 entry。</summary>
public static class EntrySource
{
    /// <summary>产品排在最前面，因为页面和宣传文案要关联它们。</summary>
    public static IReadOnlyList<EntryToImport> Load(string productsFolder)
    {
        // 先用严格的方式读一遍，格式不对就停。
        ProductFileLoader.LoadFolder(productsFolder);

        var files = Directory.GetFiles(productsFolder, "*.json").Order(StringComparer.Ordinal)
            .Select(f => JsonNode.Parse(File.ReadAllText(f))!).ToList();

        return
        [
            .. files.Select(f => ToEntry(f["product"]!, ContentModel.Product)),
            .. files.SelectMany(f => f["pages"]!.AsArray()).Select(p => ToEntry(p!, ContentModel.Page)),
            .. files.SelectMany(f => f["promos"]!.AsArray()).Select(p => ToEntry(p!, ContentModel.PromoCopy))
        ];
    }

    private static EntryToImport ToEntry(JsonNode source, ContentTypeDefinition type)
    {
        var fields = new JsonObject();
        foreach (var field in type.Fields)
        {
            var value = source[field.Id] ?? throw new InvalidDataException($"{source["id"]} 缺少字段 {field.Id}");

            // Contentful 的每个字段都按语言分开存：{ "en-CA": 值, "fr-CA": 值 }。
            // 双语字段在仓库里已经是这个格式；其他字段只放默认语言。
            var byLocale = field.Localized
                ? value.DeepClone().AsObject()
                : new JsonObject { [ContentModel.English] = ToContentfulValue(value, field.Kind) };

            // 空文字等于没有填，不写进去（例如没有过敏原的产品）。
            foreach (var empty in byLocale.Where(v => v.Value is JsonValue text && text.TryGetValue<string>(out var s) && s == "").ToList())
                byLocale.Remove(empty.Key);

            if (byLocale.Count > 0) fields[field.Id] = byLocale;
        }
        return new EntryToImport((string)source["id"]!, type.Id, fields);
    }

    private static JsonNode ToContentfulValue(JsonNode value, FieldKind kind) => kind switch
    {
        FieldKind.EntryLink => Link((string)value!),
        FieldKind.EntryLinkList => new JsonArray(value.AsArray().Select(id => (JsonNode)Link((string)id!)).ToArray()),
        _ => value.DeepClone()
    };

    private static JsonObject Link(string id) => new()
    {
        ["sys"] = new JsonObject { ["type"] = "Link", ["linkType"] = "Entry", ["id"] = id }
    };
}
