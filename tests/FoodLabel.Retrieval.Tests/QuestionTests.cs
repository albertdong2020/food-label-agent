using FoodLabel.RetrievalEval;

namespace FoodLabel.Retrieval.Tests;

public class QuestionTests
{
    private static readonly string Root = FindRoot();
    private static readonly IReadOnlyList<Question> Questions = Evaluation.LoadQuestions(Path.Combine(Root, "eval", "retrieval", "questions.json"));

    [Fact]
    public void Numbers_match_the_design()
    {
        // docs/03-retrieval-design.md 第 3 节。
        Assert.Equal(60, Questions.Count);
        Assert.Equal(60, Questions.Select(q => q.Id).Distinct().Count());
        Assert.Equal((30, 30), (Questions.Count(q => q.Language == Language.English), Questions.Count(q => q.Language == Language.French)));
        Assert.Equal((20, 24, 16), (Questions.Count(q => q.Type == "close"), Questions.Count(q => q.Type == "different"), Questions.Count(q => q.Type == "conditional")));
        Assert.Equal((36, 24), (Questions.Count(q => q.Group == "tuning"), Questions.Count(q => q.Group == "validation")));
    }

    [Fact]
    public void Every_answer_exists_in_the_same_language()
    {
        var references = PassageBuilder.LoadFolder(Path.Combine(Root, "docs", "sources", "2026-12-24"), 1200)
            .Select(p => (p.Language, p.Reference)).ToHashSet();

        Assert.All(Questions, q =>
        {
            Assert.NotEmpty(q.Answers);
            Assert.All(q.Answers, a => Assert.True(references.Contains((q.Language, a)), $"{q.Id}：{a}"));
        });
    }

    [Fact]
    public async Task Scores_are_calculated_correctly()
    {
        var question = new Question("q", Language.English, "close", "tuning", "text", ["right"]);

        var second = await Evaluation.RunAsync(new FixedSearch("wrong", "right"), [question]);
        Assert.Equal((100.0, 0.5), (Evaluation.HitRate(second), Evaluation.MeanReciprocalRank(second)));

        var sixth = await Evaluation.RunAsync(new FixedSearch("1", "2", "3", "4", "5", "right"), [question]);
        Assert.Equal((0.0, 6), (Evaluation.HitRate(sixth), sixth[0].Rank));

        var never = await Evaluation.RunAsync(new FixedSearch("wrong"), [question]);
        Assert.Equal((0.0, 0.0), (Evaluation.HitRate(never), Evaluation.MeanReciprocalRank(never)));
    }

    private sealed class FixedSearch(params string[] references) : IPassageSearch
    {
        public Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Language language, int count) =>
            Task.FromResult<IReadOnlyList<SearchResult>>(references.Take(count)
                .Select(r => new SearchResult(new Passage(r, language, r, "", r, "", ""), 1)).ToList());
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "eval", "retrieval", "questions.json"))) return dir.FullName;
        throw new DirectoryNotFoundException("找不到 eval/retrieval/questions.json");
    }
}
