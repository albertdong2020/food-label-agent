using System.Text.Json;
using System.Text.Json.Serialization;
using FoodLabel.Retrieval;

namespace FoodLabel.RetrievalEval;

/// <param name="Type">close（用词接近规范）、different（用词不同）、conditional（特定条件）。</param>
/// <param name="Group">tuning 或 validation。</param>
/// <param name="Answers">正确的条款号，找到任何一个就算对。</param>
public sealed record Question(
    string Id, Language Language, string Type, string Group,
    [property: JsonPropertyName("question")] string Text, IReadOnlyList<string> Answers);

/// <param name="Rank">第一个正确段落排第几；0 表示前 <see cref="Evaluation.Depth"/> 段里没有。</param>
public sealed record QuestionResult(Question Question, int Rank, IReadOnlyList<string> TopReferences)
{
    public bool Found => Rank is > 0 and <= Evaluation.TopCount;
}

public static class Evaluation
{
    /// <summary>标准看前 5 段。</summary>
    public const int TopCount = 5;

    /// <summary>为了看"差多少"，多取一些。</summary>
    public const int Depth = 20;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static IReadOnlyList<Question> LoadQuestions(string path) =>
        JsonSerializer.Deserialize<List<Question>>(File.ReadAllText(path), Options)!;

    public static async Task<IReadOnlyList<QuestionResult>> RunAsync(IPassageSearch search, IEnumerable<Question> questions)
    {
        List<QuestionResult> results = [];
        foreach (var question in questions)
        {
            var found = await search.SearchAsync(question.Text, question.Language, Depth);
            var references = found.Select(r => r.Passage.Reference).ToList();
            results.Add(new QuestionResult(question, references.FindIndex(question.Answers.Contains) + 1, references.Take(TopCount).ToList()));
        }
        return results;
    }

    /// <summary>前 5 段里有正确条款的比例，单位 %。</summary>
    public static double HitRate(IReadOnlyCollection<QuestionResult> results) => 100.0 * results.Count(r => r.Found) / results.Count;

    /// <summary>MRR：排第 1 得 1 分，第 2 得 1/2，第 3 得 1/3……再求平均。看正确的段落排得靠不靠前。</summary>
    public static double MeanReciprocalRank(IReadOnlyCollection<QuestionResult> results) => results.Average(r => r.Rank == 0 ? 0 : 1.0 / r.Rank);
}
