using System.Globalization;
using System.Text;
using FoodLabel.Content;

namespace FoodLabel.McpServer.Changes;

public sealed record LocatedText(string Entry, string Field, string Locale, string Text);

/// <param name="Terms">文字里出现了哪些词，写成"语言: 词"。只说明为什么列出来，不说明真的提到了这个产品。</param>
/// <param name="Texts">这个条目的全部文字，两种语言都给，方便对照。</param>
public sealed record MentionCandidate(string Entry, string ContentType, IReadOnlyList<string> LinkedProducts, IReadOnlyList<string> Terms, IReadOnlyList<LocatedText> Texts);

/// <summary>
/// 列出没有关联某个产品、但文字里可能提到它的页面和宣传文案。宁可多列，是不是真的提到由后面的步骤判断。
/// 完全不写产品名称、也不写类别的提及，这里找不到。
/// </summary>
public static class MentionFinder
{
    // 名称里的虚词，单独出现没有意义。都已去掉重音和复数。
    private static readonly HashSet<string> Ignored =
        ["and", "with", "the", "of", "in", "a", "au", "aux", "de", "du", "la", "le", "et", "en", "d", "l", "saveur"];

    // "所有产品都……"这类说法也算。
    private static readonly string[] AnyProduct = ["product", "produit"];

    public static IReadOnlyList<MentionCandidate> Find(ProductCatalog catalog, Product product)
    {
        var english = Terms(product.Name.English, CategoryWords(product.Category).English);
        var french = Terms(product.Name.French, CategoryWords(product.Category).French);

        var entries = catalog.Pages.Where(p => !p.Products.Contains(product.Id))
            .Select(p => (p.Id, Type: ContentModel.Page.Id, Linked: p.Products, Texts: Texts(p.Id, ("title", p.Title), ("body", p.Body))))
            .Concat(catalog.Promos.Where(p => p.Product != product.Id)
                .Select(p => (p.Id, Type: ContentModel.PromoCopy.Id, Linked: (IReadOnlyList<string>)[p.Product], Texts: Texts(p.Id, ("headline", p.Headline), ("body", p.Body)))));

        return (from entry in entries
                let found = entry.Texts.SelectMany(t => Words(t.Text).Where(Wanted(t.Locale).Contains).Select(w => $"{t.Locale}: {w}")).Distinct().Order(StringComparer.Ordinal).ToList()
                where found.Count > 0
                select new MentionCandidate(entry.Id, entry.Type, entry.Linked, found, entry.Texts)).ToList();

        HashSet<string> Wanted(string locale) => locale == ContentModel.English ? english : french;
    }

    private static HashSet<string> Terms(string name, string[] category) =>
        [.. Words(name).Where(w => !Ignored.Contains(w)), .. category.Concat(AnyProduct).SelectMany(Words)];

    private static List<LocatedText> Texts(string id, params (string Field, Localized<string> Text)[] fields) =>
        [.. from f in fields
            from t in new[] { (Locale: ContentModel.English, Value: f.Text.English), (Locale: ContentModel.French, Value: f.Text.French) }
            where t.Value != ""
            select new LocatedText(id, f.Field, t.Locale, t.Value)];

    private static Localized<string[]> CategoryWords(ProductCategory category) => category switch
    {
        ProductCategory.Soup => new(["soup", "broth"], ["soupe", "potage", "bouillon"]),
        ProductCategory.Cereal => new(["cereal"], ["céréale"]),
        ProductCategory.SnackBar => new(["bar"], ["barre"]),
        ProductCategory.Yogurt => new(["yogurt", "yoghurt"], ["yogourt", "yaourt", "yoghourt"]),
        ProductCategory.FrozenEntree => new(["entree", "meal", "dinner"], ["plat", "repas"]),
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    /// <summary>切成词，去掉大小写、重音和复数。英法共用一套简单的办法，不求语法正确，只求两边切得一样。</summary>
    internal static IEnumerable<string> Words(string text)
    {
        var word = new StringBuilder();
        // FormD 把 é 拆成 e 加一个重音符号，再把重音符号跳过。
        foreach (var c in text.ToLowerInvariant().Replace("œ", "oe").Normalize(NormalizationForm.FormD).Append(' '))
        {
            if (char.IsLetter(c)) word.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && word.Length > 0)
            {
                yield return Singular(word.ToString());
                word.Clear();
            }
        }
    }

    private static string Singular(string word) => word switch
    {
        { Length: > 4 } when word.EndsWith("ies") => word[..^3] + "y",
        { Length: > 3 } when word[^1] is 's' or 'x' => word[..^1],
        _ => word
    };
}
