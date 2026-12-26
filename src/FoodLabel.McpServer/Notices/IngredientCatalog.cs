using System.Text.Json;
using FoodLabel.Content;

namespace FoodLabel.McpServer.Notices;

/// <summary>可以加进配方的几种新配料。</summary>
public sealed class IngredientCatalog(string path)
{
    public IReadOnlyList<Ingredient> All { get; } = JsonSerializer.Deserialize<List<Ingredient>>(File.ReadAllText(path), ProductFileLoader.Options)!;

    /// <summary>按编号加，按英语配料表里的原文去掉。有不认识的就说明原因。</summary>
    public (Localized<string>? Ingredients, string? Problem) Apply(Product product, IReadOnlyList<string> add, IReadOnlyList<string> remove)
    {
        if (IngredientList.Split(product.Ingredients) is not { } items) return (null, "The English and French ingredient lists of this product do not match.");
        var added = add.Distinct().Select(id => All.FirstOrDefault(i => i.Id == id)).ToList();
        var removed = remove.Distinct().Select(name => items.FirstOrDefault(i => i.English == name)).ToList();
        if (added.Contains(null)) return (null, "Choose new ingredients from the list.");
        if (removed.Contains(null)) return (null, "An ingredient to remove is not in the current ingredient list.");
        if (added.Any(a => items.Any(i => i.English.Equals(a!.English, StringComparison.OrdinalIgnoreCase)))) return (null, "A new ingredient is already in the list.");
        if (removed.Count == items.Count) return (null, "At least one current ingredient has to stay.");
        return (IngredientList.Apply(items, added!, removed!), null);
    }
}
