namespace FoodLabel.Content;

/// <summary>可以选的新配料。英法名称来自官方资料，见 data/ingredients.json。</summary>
/// <param name="Source">名称在哪份官方资料里。</param>
public sealed record Ingredient(string Id, string English, string French, string Source);

/// <summary>配料表里最外层的一项，例如 "Butter (milk)"。</summary>
public sealed record IngredientItem(string English, string French);

/// <summary>按最外层的逗号切开英法两份配料表，按位置对应。</summary>
public static class IngredientList
{
    /// <summary>两份的项数不同就返回 null，要交给人。</summary>
    public static IReadOnlyList<IngredientItem>? Split(Localized<string> ingredients)
    {
        var (english, french) = (Split(ingredients.English), Split(ingredients.French));
        return english.Count == french.Count ? english.Zip(french, (e, f) => new IngredientItem(e, f)).ToList() : null;
    }

    /// <summary>去掉几项，再把新的加在最后。顺序不检查，见第 7 阶段设计稿第 3 节。</summary>
    public static Localized<string> Apply(IReadOnlyList<IngredientItem> items, IReadOnlyList<Ingredient> add, IReadOnlyList<IngredientItem> remove)
    {
        var after = items.Except(remove).Concat(add.Select(a => new IngredientItem(a.English, a.French))).ToList();
        return new(string.Join(", ", after.Select(i => i.English)), string.Join(", ", after.Select(i => i.French)));
    }

    private static List<string> Split(string list)
    {
        List<string> items = [];
        var (depth, start) = (0, 0);
        for (var i = 0; i < list.Length; i++)
        {
            if (list[i] == '(') depth++;
            else if (list[i] == ')') depth--;
            else if (list[i] == ',' && depth == 0)
            {
                items.Add(list[start..i].Trim());
                start = i + 1;
            }
        }
        items.Add(list[start..].Trim());
        return items;
    }
}
