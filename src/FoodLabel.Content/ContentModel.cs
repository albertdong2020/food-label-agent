using System.Text.Json.Nodes;

namespace FoodLabel.Content;

public enum FieldKind { Symbol, Text, Number, Boolean, SymbolList, EntryLink, EntryLinkList }

/// <param name="Id">和 data/products 里 JSON 的字段名相同。</param>
/// <param name="Allowed">只能填这些值；null 表示不限制。</param>
/// <param name="LinksTo">关联字段能指向的 content type。</param>
public sealed record FieldDefinition(
    string Id, string Name, FieldKind Kind, bool Localized = false, bool Required = true, bool Unique = false,
    string[]? Allowed = null, string? LinksTo = null);

public sealed record ContentTypeDefinition(string Id, string Name, string DisplayField, FieldDefinition[] Fields);

/// <summary>Contentful 的 3 个 content type，见 docs/02-content-design.md 第 1 节。</summary>
public static class ContentModel
{
    public const string English = "en-CA";
    public const string French = "fr-CA";

    public static readonly ContentTypeDefinition Product = new("product", "Product", "name",
    [
        new("sku", "SKU", FieldKind.Symbol, Unique: true),
        new("category", "Category", FieldKind.Symbol, Allowed: ["soup", "cereal", "snackBar", "yogurt", "frozenEntree"]),
        new("name", "Name", FieldKind.Symbol, Localized: true),
        new("ingredients", "Ingredients", FieldKind.Text, Localized: true),
        new("allergenStatement", "Allergen statement", FieldKind.Symbol, Localized: true, Required: false),
        new("intendedFor", "Intended for", FieldKind.Symbol, Allowed: ["ChildrenAndOrAdults", "ChildrenOneToUnderFourOnly"]),
        new("isMainDish", "Is main dish", FieldKind.Boolean),
        new("isPrepackagedMeal", "Is prepackaged meal", FieldKind.Boolean),
        new("referenceAmountIsForPreparedFoodOnly", "Reference amount is for prepared food only", FieldKind.Boolean),
        new("servingSizeValue", "Serving size", FieldKind.Number),
        new("servingSizeUnit", "Serving size unit", FieldKind.Symbol, Allowed: ["g", "mL"]),
        new("referenceAmountItem", "Reference amount item", FieldKind.Symbol),
        new("referenceAmountValue", "Reference amount", FieldKind.Number),
        new("referenceAmountUnit", "Reference amount unit", FieldKind.Symbol, Allowed: ["g", "mL"]),
        new("saturatedFatGrams", "Saturated fat (g)", FieldKind.Number),
        new("transFatGrams", "Trans fat (g)", FieldKind.Number),
        new("sugarsGrams", "Sugars (g)", FieldKind.Number),
        new("sodiumMilligrams", "Sodium on label (mg)", FieldKind.Number),
        new("unroundedSodiumMilligrams", "Sodium before rounding (mg)", FieldKind.Number),
        new("calciumMilligrams", "Calcium (mg)", FieldKind.Number),
        new("frontSymbolNutrients", "Nutrients in front symbol", FieldKind.SymbolList, Required: false, Allowed: ["SaturatedFat", "Sugars", "Sodium"]),
        new("frontClaims", "Front claims", FieldKind.SymbolList, Localized: true, Required: false)
    ]);

    public static readonly ContentTypeDefinition Page = new("page", "Page", "title",
    [
        new("title", "Title", FieldKind.Symbol, Localized: true),
        new("pageType", "Page type", FieldKind.Symbol, Allowed: ["product", "recipe"]),
        new("products", "Products", FieldKind.EntryLinkList, LinksTo: "product"),
        new("body", "Body", FieldKind.Text, Localized: true)
    ]);

    public static readonly ContentTypeDefinition PromoCopy = new("promoCopy", "Promo copy", "headline",
    [
        new("headline", "Headline", FieldKind.Symbol, Localized: true),
        new("product", "Product", FieldKind.EntryLink, LinksTo: "product"),
        new("channel", "Channel", FieldKind.Symbol, Allowed: ["newsletter", "store", "social"]),
        new("body", "Body", FieldKind.Text, Localized: true)
    ]);

    public static readonly ContentTypeDefinition[] All = [Product, Page, PromoCopy];

    /// <summary>转成 Contentful 的 content type 格式。</summary>
    public static JsonObject ToJson(ContentTypeDefinition type) => new()
    {
        ["name"] = type.Name,
        ["displayField"] = type.DisplayField,
        ["fields"] = new JsonArray(type.Fields.Select(f => (JsonNode)ToJson(f)).ToArray())
    };

    private static JsonObject ToJson(FieldDefinition f)
    {
        var values = f.Allowed is null
            ? null
            : new JsonObject { ["in"] = new JsonArray(f.Allowed.Select(a => (JsonNode)a).ToArray()) };
        var links = f.LinksTo is null ? null : new JsonObject { ["linkContentType"] = new JsonArray(f.LinksTo) };

        var json = new JsonObject { ["id"] = f.Id, ["name"] = f.Name, ["localized"] = f.Localized, ["required"] = f.Required };
        JsonArray validations = f.Unique ? [new JsonObject { ["unique"] = true }] : [];

        switch (f.Kind)
        {
            // 列表的限制写在 items 里，不写在字段上。
            case FieldKind.SymbolList:
                json["type"] = "Array";
                json["items"] = new JsonObject { ["type"] = "Symbol", ["validations"] = values is null ? [] : new JsonArray(values) };
                break;
            case FieldKind.EntryLinkList:
                json["type"] = "Array";
                json["items"] = new JsonObject { ["type"] = "Link", ["linkType"] = "Entry", ["validations"] = new JsonArray(links) };
                break;
            case FieldKind.EntryLink:
                json["type"] = "Link";
                json["linkType"] = "Entry";
                validations.Add(links);
                break;
            default:
                json["type"] = f.Kind.ToString();
                if (values is not null) validations.Add(values);
                break;
        }
        json["validations"] = validations;
        return json;
    }
}
