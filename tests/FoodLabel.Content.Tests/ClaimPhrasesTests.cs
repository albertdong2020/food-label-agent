using System.Net;
using System.Text.RegularExpressions;
using FoodLabel.Rules;

namespace FoodLabel.Content.Tests;

/// <summary>检查"检查工具"本身：措辞来自官方表，而且认得准。</summary>
public class ClaimPhrasesTests
{
    [Fact]
    public void Every_phrase_is_in_the_official_tables()
    {
        var english = Read("claims-table.html");
        var french = Read("claims-table-fr.html");

        Assert.All(ClaimPhrases.Clear.SelectMany(c => c.English).Concat(ClaimPhrases.Ambiguous.English),
            p => Assert.Contains($"\"{p}\"", english));
        Assert.All(ClaimPhrases.Clear.SelectMany(c => c.French).Concat(ClaimPhrases.Ambiguous.French),
            p => Assert.Contains($"« {p} »", french));
    }

    [Theory]
    [InlineData("Our soup is LOW IN SODIUM.", false, ClaimSubject.LowInSodium)]
    [InlineData("No sodium added", false, ClaimSubject.NoAddedSodium)]
    [InlineData("No sugar added", false, ClaimSubject.NoAddedSugars)]
    [InlineData("Sans sucre ajouté", true, ClaimSubject.NoAddedSugars)]
    [InlineData("a une faible teneur en sodium", true, ClaimSubject.LowInSodium)]
    [InlineData("teneur réduite en sodium", true, ClaimSubject.ReducedInSodium)]
    public void Finds_exactly_one_claim(string text, bool french, ClaimSubject expected) =>
        Assert.Equal(expected, Assert.Single(ClaimPhrases.Find(text, french)));

    [Fact]
    public void Ambiguous_wording_is_not_treated_as_clear()
    {
        Assert.Empty(ClaimPhrases.Find("Lower in sodium", french: false));
        Assert.True(ClaimPhrases.HasAmbiguous("Lower in sodium", french: false));
        Assert.True(ClaimPhrases.HasAmbiguous("moins de sodium", french: true));
    }

    private static string Read(string file)
    {
        var html = File.ReadAllText(Path.Combine(TestData.Root, "docs", "sources", "2026-12-24", file));
        return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")), @"\s+", " ");
    }
}
