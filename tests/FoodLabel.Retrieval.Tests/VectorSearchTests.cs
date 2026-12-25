using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace FoodLabel.Retrieval.Tests;

public sealed class VectorSearchTests : IDisposable
{
    private readonly string _cacheFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.bin");

    public void Dispose() => File.Delete(_cacheFile);

    [Fact]
    public async Task Closest_direction_wins_within_the_language()
    {
        var embedder = new FakeEmbedder(new()
        {
            ["\nsalt"] = [1, 0], ["\nsugar"] = [0, 5], ["\nsel"] = [1, 0], ["less sodium"] = [0.9f, 0.1f]
        });
        var search = await VectorSearch.CreateAsync(
            [Passage("salt", Language.English), Passage("sugar", Language.English), Passage("sel", Language.French)], embedder);

        var results = await search.SearchAsync("less sodium", Language.English, 5);

        // sugar 的向量更长，但只比较方向，所以 salt 排第一。
        Assert.Equal(new[] { "salt", "sugar" }, results.Select(r => r.Passage.Id));
    }

    [Fact]
    public async Task Hybrid_rewards_passages_that_both_methods_find()
    {
        var hybrid = new HybridSearch(new FixedSearch("a", "both", "b"), new FixedSearch("c", "both", "d"));

        var results = await hybrid.SearchAsync("", Language.English, 5);

        Assert.Equal("both", results[0].Passage.Id);
        Assert.Equal(2.0 / 62, results[0].Score, 10);
        Assert.Equal(5, results.Count);
    }

    [Fact]
    public async Task Cache_embeds_each_text_once_even_after_restart()
    {
        var inner = new FakeEmbedder(new() { ["a"] = [1, 2], ["b"] = [3, 4], ["c"] = [5, 6] });

        await new CachedEmbedder(inner, _cacheFile, "model").EmbedAsync(["a", "b", "a"]);
        Assert.Equal("a b", string.Join(" ", inner.Requested));

        var restarted = new CachedEmbedder(inner, _cacheFile, "model");
        Assert.Equal(1, restarted.CountMissing(["a", "b", "c"]));
        var vectors = await restarted.EmbedAsync(["c", "a"]);

        Assert.Equal("a b c", string.Join(" ", inner.Requested));
        Assert.Equal(new float[] { 5, 6 }, vectors[0]);
        Assert.Equal(new float[] { 1, 2 }, vectors[1]);
        // 换了模型，旧的向量不能用。
        Assert.Equal(1, new CachedEmbedder(inner, _cacheFile, "other model").CountMissing(["a"]));
    }

    [Fact]
    public async Task Finished_batches_are_kept_when_a_later_batch_fails()
    {
        var texts = Enumerable.Range(0, 40).Select(i => $"text {i}").ToList();
        var inner = new FakeEmbedder(texts.ToDictionary(t => t, _ => new float[] { 1 })) { FailOnCall = 2 };

        await Assert.ThrowsAsync<EmbeddingException>(() => new CachedEmbedder(inner, _cacheFile, "model").EmbedAsync(texts));

        Assert.Equal(8, new CachedEmbedder(inner, _cacheFile, "model").CountMissing(texts)); // 每批 32 个
    }

    [Fact]
    public async Task Azure_request_is_correct_and_waits_when_rate_limited()
    {
        var handler = new FakeAzure { RateLimited = 1 };
        List<TimeSpan> waits = [];
        var embedder = new AzureEmbedder(new HttpClient(handler), "https://name.openai.azure.com/some/path", () => Task.FromResult("secret-token"), "embed-small",
            t => { waits.Add(t); return Task.CompletedTask; });

        var vectors = await embedder.EmbedAsync(["first", "second"]);

        Assert.Equal("https://name.openai.azure.com/openai/v1/embeddings", handler.Url);
        Assert.Equal("embed-small", (string)handler.Body!["model"]!);
        Assert.Equal(new[] { 0f, 1f }, vectors.Select(v => v[0])); // 返回时故意倒序
        Assert.Equal(7, embedder.TokensUsed);
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(waits));
    }

    [Fact]
    public async Task Azure_errors_do_not_reveal_the_token()
    {
        var embedder = new AzureEmbedder(new HttpClient(new FakeAzure()), "https://name.openai.azure.com", () => Task.FromResult("wrong-token"), "embed-small");
        var error = await Assert.ThrowsAsync<EmbeddingException>(() => embedder.EmbedAsync(["text"]));

        Assert.Contains("401", error.Message);
        Assert.DoesNotContain("wrong-token", error.ToString());
    }

    private static Passage Passage(string id, Language language) => new(id, language, id, "", id, "url", "file");

    private sealed class FakeEmbedder(Dictionary<string, float[]> vectors) : IEmbedder
    {
        public readonly List<string> Requested = [];
        public int FailOnCall;
        private int _calls;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts)
        {
            if (++_calls == FailOnCall) throw new EmbeddingException("失败");
            Requested.AddRange(texts);
            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(t => vectors[t]).ToList());
        }
    }

    private sealed class FixedSearch(params string[] ids) : IPassageSearch
    {
        public Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Language language, int count) =>
            Task.FromResult<IReadOnlyList<SearchResult>>(ids.Select(id => new SearchResult(Passage(id, language), 1)).ToList());
    }

    private sealed class FakeAzure : HttpMessageHandler
    {
        public int RateLimited;
        public string? Url;
        public JsonNode? Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.ToString() != "Bearer secret-token") return Reply(HttpStatusCode.Unauthorized, "{}");
            if (RateLimited-- > 0)
            {
                var limited = Reply(HttpStatusCode.TooManyRequests, "{}");
                limited.Headers.Add("Retry-After", "3");
                return limited;
            }
            Url = request.RequestUri!.ToString();
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            return Reply(HttpStatusCode.OK, """
                {"data":[{"index":1,"embedding":[1,0]},{"index":0,"embedding":[0,1]}],"usage":{"total_tokens":7}}
                """);
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
