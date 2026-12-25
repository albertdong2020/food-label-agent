using FoodLabel.Retrieval;

namespace FoodLabel.McpServer;

/// <summary>规范的全部段落。第一次用到时才加载。</summary>
public sealed class RegulationLibrary(RepositoryFiles files)
{
    private const int MaxLength = 1200;
    private readonly Lazy<IReadOnlyList<Passage>> _passages = new(() => PassageBuilder.LoadFolder(files.Sources, MaxLength));

    public IReadOnlyList<Passage> Passages => _passages.Value;
}

/// <summary>第 3 阶段选定的检索：向量，每段最多 1200 字符。第一次用到时才加载。</summary>
public sealed class RegulationSearch(RepositoryFiles files, RegulationLibrary library, IEmbedder azure) : IPassageSearch
{
    private const string Model = "text-embedding-3-small";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private VectorSearch? _search;

    public async Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Language language, int count) =>
        await (await GetSearchAsync()).SearchAsync(query, language, count);

    private async Task<VectorSearch> GetSearchAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_search is not null) return _search;

            var passages = library.Passages;
            var cache = new CachedEmbedder(azure, files.EmbeddingCache, Model);
            // server 不自己算段落的向量，免得不知不觉用掉和 AIResumeSite 共用的额度。
            var missing = cache.CountMissing(passages.Select(VectorSearch.EmbeddingText));
            if (missing > 0)
                throw new InvalidOperationException($"缺少 {missing} 段的向量，请先运行 dotnet run --project src/FoodLabel.RetrievalEval -- compare");

            // 问题的向量直接问 Azure，不写进缓存文件。
            return _search = await VectorSearch.CreateAsync(passages, cache, queryEmbedder: azure);
        }
        finally
        {
            _lock.Release();
        }
    }
}
