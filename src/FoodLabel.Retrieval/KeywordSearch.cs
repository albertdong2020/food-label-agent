namespace FoodLabel.Retrieval;

public sealed record SearchResult(Passage Passage, double Score);

public interface IPassageSearch
{
    /// <summary>只在同一种语言的段落里找，按分数从高到低。</summary>
    Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Language language, int count);
}

/// <summary>
/// BM25 关键词检索。一个词在段落里出现得越多，分数越高；在越少的段落里出现，越重要；段落越长，分数打折越多。
/// </summary>
public sealed class KeywordSearch : IPassageSearch
{
    // 标准的默认值。K1 控制重复出现的词还能加多少分，B 控制按长度打折的力度。
    private const double K1 = 1.2;
    private const double B = 0.75;

    private sealed record Document(Passage Passage, Dictionary<string, int> Counts, int Length);

    private sealed record LanguageIndex(List<Document> Documents, Dictionary<string, int> DocumentFrequency, double AverageLength);

    private readonly Dictionary<Language, LanguageIndex> _indexes;

    public KeywordSearch(IEnumerable<Passage> passages) =>
        _indexes = passages.GroupBy(p => p.Language).ToDictionary(g => g.Key, BuildIndex);

    public Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Language language, int count)
    {
        var index = _indexes[language];
        var words = Tokenizer.Tokenize(query).Distinct().Where(index.DocumentFrequency.ContainsKey).ToList();

        IReadOnlyList<SearchResult> results = index.Documents
            .Select(d => new SearchResult(d.Passage, words.Sum(w => Score(index, d, w))))
            .Where(r => r.Score > 0)
            // 同分时按 Id 排，保证每次结果一样。
            .OrderByDescending(r => r.Score).ThenBy(r => r.Passage.Id, StringComparer.Ordinal)
            .Take(count).ToList();
        return Task.FromResult(results);
    }

    private static double Score(LanguageIndex index, Document document, string word)
    {
        var count = document.Counts.GetValueOrDefault(word);
        if (count == 0) return 0;

        double containing = index.DocumentFrequency[word];
        var rarity = Math.Log(1 + (index.Documents.Count - containing + 0.5) / (containing + 0.5));
        var lengthPenalty = 1 - B + B * document.Length / index.AverageLength;
        return rarity * count * (K1 + 1) / (count + K1 * lengthPenalty);
    }

    private static LanguageIndex BuildIndex(IEnumerable<Passage> passages)
    {
        var documents = passages.Select(p =>
        {
            var words = Tokenizer.Tokenize($"{p.Context} {p.Text}");
            return new Document(p, words.CountBy(w => w).ToDictionary(), words.Count);
        }).ToList();

        var frequency = documents.SelectMany(d => d.Counts.Keys).CountBy(w => w).ToDictionary();
        return new LanguageIndex(documents, frequency, documents.Average(d => d.Length));
    }
}
