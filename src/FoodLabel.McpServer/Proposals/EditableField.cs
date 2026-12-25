using System.Text.Json.Nodes;
using FoodLabel.Content;

namespace FoodLabel.McpServer.Proposals;

/// <summary>agent 可以建议修改的字段：只有双语的文字字段。数字、营养数据、标志和关联都不是双语字段，所以改不了。</summary>
public sealed record EditableField(FieldDefinition Definition)
{
    private const int MaxSymbolLength = 256;
    private const int MaxTextLength = 50_000;

    private bool IsList => Definition.Kind == FieldKind.SymbolList;

    public static IReadOnlyList<EditableField> For(string contentType) =>
        ContentModel.All.Single(t => t.Id == contentType).Fields.Where(f => f.Localized).Select(f => new EditableField(f)).ToList();

    /// <summary>读出文字。列表写成一行一项，没有填就是空文字。</summary>
    public string Read(JsonObject fields, string locale) => fields[Definition.Id]?[locale] switch
    {
        null => "",
        JsonArray list => string.Join('\n', list.Select(v => (string)v!)),
        var value => (string)value!
    };

    /// <summary>返回改好的一份新字段，其他字段原样保留。</summary>
    public JsonObject Write(JsonObject fields, string locale, string text)
    {
        var result = fields.DeepClone().AsObject();
        var byLocale = result[Definition.Id] as JsonObject;
        if (byLocale is null) result[Definition.Id] = byLocale = [];

        if (IsList) byLocale[locale] = new JsonArray(Lines(text).Select(l => (JsonNode)l).ToArray());
        else if (text == "") byLocale.Remove(locale);
        else byLocale[locale] = text;

        // 空的字段不保留，和导入时的做法一样。
        if (byLocale.Count == 0) result.Remove(Definition.Id);
        return result;
    }

    public string Normalize(string text) => IsList ? string.Join('\n', Lines(text)) : text.Trim();

    /// <summary>不合格的原因；null 表示可以。</summary>
    public string? FindProblem(string text)
    {
        if (text == "" && Definition.Required) return $"{Definition.Id} cannot be empty.";
        if (Definition.Kind == FieldKind.Text) return text.Length > MaxTextLength ? $"{Definition.Id} is longer than {MaxTextLength} characters." : null;
        if (!IsList && text.Contains('\n')) return $"{Definition.Id} must be a single line.";
        return text.Split('\n').Any(l => l.Length > MaxSymbolLength) ? $"{Definition.Id} is longer than {MaxSymbolLength} characters." : null;
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
