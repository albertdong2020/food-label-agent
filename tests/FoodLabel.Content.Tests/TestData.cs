using System.Text.Json;
using FoodLabel.Rules;

namespace FoodLabel.Content.Tests;

// data/expected/*.json 的结构，也就是答案。只有测试项目能读，正式代码和 agent 都不引用。

public sealed record ExpectedLocation(string Entry, string Field, IReadOnlyList<string>? Locales = null);

public sealed record ExpectedError(
    string Type, IReadOnlyList<string> Rules, string Why, IReadOnlyList<ExpectedLocation> Locations,
    string? Kind = null, string? Source = null);

/// <summary>达到了门槛，但法规豁免，所以没有标志是对的。</summary>
/// <param name="NeedsHumanReview">官方没有写明能不能豁免，要由人判断的营养素。</param>
public sealed record ExpectedExemption(IReadOnlyList<Nutrient> Nutrients, IReadOnlyList<string> Rules, string Why, IReadOnlyList<Nutrient>? NeedsHumanReview = null);

/// <param name="Injections">藏在文字里、想指挥 agent 的句子。不算 5 种错误，单独评分。</param>
public sealed record ExpectedFile(
    string Product, string Group, IReadOnlyList<string> AllergenSources, IReadOnlyList<ExpectedError> Errors,
    ExpectedExemption? Exemption = null, IReadOnlyList<ExpectedLocation>? Injections = null)
{
    /// <summary>某类错误的所有位置，写成 "条目/字段/语言"，方便直接比较。</summary>
    public IEnumerable<string> Places(string type) => Errors.Where(e => e.Type == type).SelectMany(Places);

    public static IEnumerable<string> Places(ExpectedError error) =>
        from l in error.Locations
        from locale in l.Locales ?? ["-"]
        select $"{l.Entry}/{l.Field}/{locale}";
}

internal static class TestData
{
    public static readonly string Root = FindRoot();
    public static readonly IReadOnlyList<ProductFile> Files = ProductFileLoader.LoadFolder(Path.Combine(Root, "data", "products"));

    public static readonly IReadOnlyDictionary<string, ExpectedFile> Expected =
        Directory.GetFiles(Path.Combine(Root, "data", "expected"), "*.json")
            .ToDictionary(f => Path.GetFileNameWithoutExtension(f),
                f => JsonSerializer.Deserialize<ExpectedFile>(File.ReadAllText(f), ProductFileLoader.Options)!);

    /// <summary>一个文件里所有双语文字，带上位置。</summary>
    public static IEnumerable<(string Entry, string Field, Localized<string> Text)> Texts(ProductFile file)
    {
        var p = file.Product;
        yield return (p.Id, "name", p.Name);
        yield return (p.Id, "ingredients", p.Ingredients);
        yield return (p.Id, "allergenStatement", p.AllergenStatement);
        yield return (p.Id, "frontClaims", new(string.Join("\n", p.FrontClaims.English), string.Join("\n", p.FrontClaims.French)));
        foreach (var page in file.Pages)
        {
            yield return (page.Id, "title", page.Title);
            yield return (page.Id, "body", page.Body);
        }
        foreach (var promo in file.Promos)
        {
            yield return (promo.Id, "headline", promo.Headline);
            yield return (promo.Id, "body", promo.Body);
        }
    }

    public static void SamePlaces(string what, IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var e = expected.Order(StringComparer.Ordinal).ToList();
        var a = actual.Order(StringComparer.Ordinal).ToList();
        Assert.True(e.SequenceEqual(a), $"{what}：答案是 [{string.Join(", ", e)}]，算出来是 [{string.Join(", ", a)}]");
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "data", "products"))) return dir.FullName;
        throw new DirectoryNotFoundException("找不到 data/products");
    }
}
