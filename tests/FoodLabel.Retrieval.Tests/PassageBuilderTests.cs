using System.Net;
using System.Text.RegularExpressions;
using FoodLabel.Rules;

namespace FoodLabel.Retrieval.Tests;

/// <summary>标准见 docs/decisions.md 第 14 条。</summary>
public class PassageBuilderTests
{
    private const int MaxLength = 1200;

    private static readonly string SourceFolder = FindSourceFolder();
    private static readonly IReadOnlyList<Passage> Passages = PassageBuilder.LoadFolder(SourceFolder, MaxLength);

    [Theory]
    [InlineData(1200)]
    [InlineData(500)]
    public void Every_passage_is_word_for_word_in_the_source(int maxLength)
    {
        var pages = Directory.GetFiles(SourceFolder, "*.html").ToDictionary(f => Path.GetFileName(f), f => ToPlainText(File.ReadAllText(f)));

        Assert.All(PassageBuilder.LoadFolder(SourceFolder, maxLength), p => Assert.Contains(p.Text, pages[p.SourceFile]));
    }

    [Fact]
    public void Every_quote_used_by_the_rules_can_be_retrieved() =>
        Assert.All(Citations.All(), c =>
            Assert.True(Passages.Any(p => p.SourceFile == c.SourceFile && (p.Text.Contains(c.Quote) || p.Context.Contains(c.Quote))), c.Quote));

    [Fact]
    public void English_and_french_have_the_same_references()
    {
        // 定义的条款号带有词条名称，两种语言不同，所以不比较。
        var english = References(Language.English);
        var french = References(Language.French);

        Assert.True(english.SetEquals(french),
            $"只有英语：{string.Join("; ", english.Except(french))}\n只有法语：{string.Join("; ", french.Except(english))}");

        static HashSet<string> References(Language language) =>
            Passages.Where(p => p.Language == language && !p.Reference.Contains('"')).Select(p => p.Reference).ToHashSet();
    }

    [Theory]
    [InlineData("FDR B.01.350(2)", "whichever is greater", "selon la plus élevée de ces quantités")]
    [InlineData("FDR B.01.503(1.1)", "nutrition symbol", "symbole nutritionnel")]
    [InlineData("Claims table, item 32", "140 mg or less of sodium", "au plus 140 mg de sodium")]
    [InlineData("Reference amounts, item T.1", "All varieties of soup", "soupe")]
    [InlineData("Daily values, Part 1, item 6", "2300 mg", "2 300 mg")]
    [InlineData("Guide 4.3", "rounding rules", "règles d’arrondissement")]
    public void Known_references_have_the_expected_text(string reference, string english, string french)
    {
        Assert.Contains(Passages, p => p.Reference == reference && p.Language == Language.English && p.Text.Contains(english));
        Assert.Contains(Passages, p => p.Reference == reference && p.Language == Language.French
            && p.Text.Replace('\'', '’').Contains(french, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Ids_are_unique_and_nothing_is_empty()
    {
        Assert.Equal(Passages.Count, Passages.Select(p => p.Id).Distinct().Count());
        Assert.All(Passages, p => Assert.False(string.IsNullOrWhiteSpace(p.Text) || string.IsNullOrWhiteSpace(p.Reference) || p.Url == "", p.Id));
    }

    [Fact]
    public void Smaller_maximum_gives_more_passages_with_the_same_references()
    {
        var small = PassageBuilder.LoadFolder(SourceFolder, 500);

        Assert.True(small.Count > Passages.Count);
        Assert.True(small.Select(p => p.Reference).ToHashSet().SetEquals(Passages.Select(p => p.Reference)));
    }

    // 故意不用 FoodLabel.Retrieval 里的解析器，这样才算独立核对。只去掉标签和脚注标记，合并空白。
    private static string ToPlainText(string html)
    {
        html = Regex.Replace(html, @"<!--.*?-->|<(script|style)\b.*?</\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<sup\b[^>]*>(?:(?!</sup>).)*fn-lnk.*?</sup>", "", RegexOptions.Singleline);
        html = Regex.Replace(html, @"</?(p|div|li|ul|ol|td|th|tr|table|thead|tbody|br|h\d|dd|dt|dl|caption|section|figure|figcaption|details|aside)\b[^>]*>", " ", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<[^>]+>", "");
        return Regex.Replace(WebUtility.HtmlDecode(html), @"\s+", " ");
    }

    private static string FindSourceFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "sources", "2026-12-24");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("找不到 docs/sources/2026-12-24");
    }
}
