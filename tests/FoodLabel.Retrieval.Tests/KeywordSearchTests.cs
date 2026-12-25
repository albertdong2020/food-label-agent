namespace FoodLabel.Retrieval.Tests;

public class KeywordSearchTests
{
    [Theory]
    [InlineData("Low in SODIUM", "low in sodium")]
    [InlineData("au plus 2 300 mg", "au plus 2300 mg")] // 法语的千位空格
    [InlineData("2,300 mg", "2300 mg")]
    [InlineData("0,5 g et 0.5 g", "0.5 g et 0.5 g")]
    [InlineData("élevée, œuf", "elevee oeuf")]
    [InlineData("≥ 15% DV", "15 % dv")]
    [InlineData("l’étiquette", "l etiquette")]
    public void Tokenizes(string text, string expected) =>
        Assert.Equal(expected, string.Join(" ", Tokenizer.Tokenize(text)));

    [Fact]
    public async Task Rare_words_count_more_and_languages_are_separate()
    {
        var search = new KeywordSearch(
        [
            Passage("a", Language.English, "the food contains sodium"),
            Passage("b", Language.English, "the food the food the food"),
            Passage("c", Language.English, "the label shows the name"),
            Passage("d", Language.French, "sodium sodium sodium")
        ]);

        var results = await search.SearchAsync("the sodium", Language.English, 10);

        Assert.Equal("a", results[0].Passage.Id);
        Assert.DoesNotContain(results, r => r.Passage.Language == Language.French);
    }

    [Fact]
    public async Task Unknown_words_return_nothing() =>
        Assert.Empty(await new KeywordSearch([Passage("a", Language.English, "sodium")]).SearchAsync("xyz", Language.English, 5));

    private static Passage Passage(string id, Language language, string text) => new(id, language, id, "", text, "url", "file");
}
