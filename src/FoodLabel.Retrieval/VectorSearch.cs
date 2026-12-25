namespace FoodLabel.Retrieval;

/// <summary>向量检索：找意思最接近的段落，不要求用词相同。</summary>
public sealed class VectorSearch : IPassageSearch
{
    private readonly IEmbedder _embedder;
    private readonly IReadOnlyList<(Passage Passage, float[] Vector)> _items;

    private VectorSearch(IEmbedder embedder, IReadOnlyList<(Passage, float[])> items) => (_embedder, _items) = (embedder, items);

    /// <summary>用来算向量的文字，和关键词检索的范围相同。</summary>
    public static string EmbeddingText(Passage passage) => $"{passage.Context}\n{passage.Text}";

    /// <param name="queryEmbedder">给问题算向量用；不填就和段落用同一个。</param>
    public static async Task<VectorSearch> CreateAsync(IReadOnlyList<Passage> passages, IEmbedder embedder, IEmbedder? queryEmbedder = null)
    {
        var vectors = await embedder.EmbedAsync(passages.Select(EmbeddingText).ToList());
        return new VectorSearch(queryEmbedder ?? embedder, passages.Zip(vectors, (p, v) => (p, Normalize(v))).ToList());
    }

    public async Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Language language, int count)
    {
        var target = Normalize((await _embedder.EmbedAsync([query]))[0]);
        return _items.Where(i => i.Passage.Language == language)
            .Select(i => new SearchResult(i.Passage, Dot(target, i.Vector)))
            .OrderByDescending(r => r.Score).ThenBy(r => r.Passage.Id, StringComparer.Ordinal)
            .Take(count).ToList();
    }

    // 长度都变成 1 之后，点积就是余弦相似度：1 表示方向相同，0 表示无关。
    private static float[] Normalize(float[] vector)
    {
        var length = Math.Sqrt(Dot(vector, vector));
        return vector.Select(v => (float)(v / length)).ToArray();
    }

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }
}

/// <summary>
/// 混合检索，Reciprocal Rank Fusion：只看名次，不看分数，因为 BM25 和余弦相似度的分数不能直接相加。
/// </summary>
public sealed class HybridSearch(params IPassageSearch[] searches) : IPassageSearch
{
    private const int RankConstant = 60;
    private const int Candidates = 50;

    public async Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Language language, int count)
    {
        Dictionary<string, SearchResult> combined = [];
        foreach (var search in searches)
        {
            var results = await search.SearchAsync(query, language, Candidates);
            for (var i = 0; i < results.Count; i++)
            {
                var passage = results[i].Passage;
                var previous = combined.GetValueOrDefault(passage.Id)?.Score ?? 0;
                combined[passage.Id] = new SearchResult(passage, previous + 1.0 / (RankConstant + i + 1));
            }
        }
        return combined.Values.OrderByDescending(r => r.Score).ThenBy(r => r.Passage.Id, StringComparer.Ordinal).Take(count).ToList();
    }
}
