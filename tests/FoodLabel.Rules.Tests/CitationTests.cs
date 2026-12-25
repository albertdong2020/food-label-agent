using System.Net;
using System.Text.RegularExpressions;
using static FoodLabel.Rules.Tests.TestProducts;

namespace FoodLabel.Rules.Tests;

public class CitationTests
{
    private static readonly string SourceFolder = FindSourceFolder();

    [Fact]
    public void Every_quote_exists_word_for_word_in_the_downloaded_source()
    {
        var pages = Directory.GetFiles(SourceFolder, "*.html")
            .ToDictionary(f => Path.GetFileName(f), f => ToPlainText(File.ReadAllText(f)));

        Assert.All(Citations.All(), c => Assert.Contains(c.Quote, pages[c.SourceFile]));
    }

    [Fact]
    public void Every_conclusion_has_citations()
    {
        var result = NutritionSymbolCalculator.Assess(Plain with { SodiumMilligrams = 500 });

        Assert.All(result.Findings, f => Assert.NotEmpty(f.Citations));
        Assert.NotEmpty(result.NotChecked);
    }

    // 只去掉 HTML 标签、合并空白，不改动任何文字。
    private static string ToPlainText(string html)
    {
        html = Regex.Replace(html, @"<(script|style)\b.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        // 块级标签和单元格换成空格；行内标签（如 <em>）直接去掉，免得在词中间多出空格。
        html = Regex.Replace(html, @"</?(p|div|li|ul|ol|td|th|tr|table|thead|tbody|br|h\d|dd|dt|caption)\b[^>]*>", " ", RegexOptions.IgnoreCase);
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
