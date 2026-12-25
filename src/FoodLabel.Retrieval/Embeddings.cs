using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace FoodLabel.Retrieval;

public interface IEmbedder
{
    /// <summary>每段文字一个向量，顺序和输入相同。意思相近的文字，向量方向也相近。</summary>
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts);
}

public sealed class EmbeddingException(string message) : Exception(message);

/// <summary>调用 Azure OpenAI 的 embeddings 接口。</summary>
public sealed class AzureEmbedder : IEmbedder
{
    private const int MaxAttempts = 8;

    private readonly HttpClient _http;
    private readonly string _url;
    private readonly string _deployment;
    private readonly Func<Task<string>> _getAccessToken;
    private readonly Func<TimeSpan, Task> _wait;

    /// <summary>到目前为止用了多少 token，由 Azure 返回。</summary>
    public int TokensUsed { get; private set; }

    /// <param name="endpoint">只用其中的主机名，后面多带了路径也没关系。</param>
    /// <param name="getAccessToken">
    /// 取 Entra ID 的 token，每次请求前调用，因为 token 大约一小时就过期。资源关闭了 API key（disableLocalAuth），所以不支持 key。
    /// </param>
    public AzureEmbedder(HttpClient http, string endpoint, Func<Task<string>> getAccessToken, string deployment, Func<TimeSpan, Task>? wait = null)
    {
        _http = http;
        _getAccessToken = getAccessToken;
        _url = new Uri(endpoint).GetLeftPart(UriPartial.Authority) + "/openai/v1/embeddings";
        _deployment = deployment;
        _wait = wait ?? Task.Delay;
    }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = JsonContent.Create(new { model = _deployment, input = texts }) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _getAccessToken());
            using var response = await _http.SendAsync(request);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                await _wait(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * attempt));
                continue;
            }

            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new EmbeddingException($"Azure OpenAI 返回 {(int)response.StatusCode}：token 可能过期了，或者账号没有 Cognitive Services OpenAI User 角色\n{body}");
            if (!response.IsSuccessStatusCode)
                throw new EmbeddingException($"Azure OpenAI 返回 {(int)response.StatusCode}：{body}");

            var json = JsonNode.Parse(body)!;
            TokensUsed += (int)json["usage"]!["total_tokens"]!;
            // 用 index 对应输入，不依赖返回的顺序。
            return json["data"]!.AsArray().OrderBy(d => (int)d!["index"]!)
                .Select(d => d!["embedding"]!.AsArray().Select(v => (float)v!).ToArray()).ToList();
        }
    }
}

/// <summary>把算过的向量存在文件里，同一段文字只算一次。</summary>
/// <param name="model">换模型后向量不能混用，所以它也是缓存键的一部分。</param>
/// <param name="onProgress">参数是已完成和总共要算的数量。</param>
public sealed class CachedEmbedder(IEmbedder inner, string cacheFile, string model, Action<int, int>? onProgress = null) : IEmbedder
{
    private const int BatchSize = 32;

    private readonly Dictionary<string, float[]> _cache = Read(cacheFile);

    public int CountMissing(IEnumerable<string> texts) => texts.Select(Key).Distinct().Count(k => !_cache.ContainsKey(k));

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts)
    {
        var missing = texts.DistinctBy(Key).Where(t => !_cache.ContainsKey(Key(t))).ToList();
        var done = 0;
        foreach (var batch in missing.Chunk(BatchSize))
        {
            var vectors = await inner.EmbedAsync(batch);
            Append(batch.Zip(vectors, (text, vector) => (Key(text), vector)));
            onProgress?.Invoke(done += batch.Length, missing.Count);
        }
        return texts.Select(t => _cache[Key(t)]).ToList();
    }

    private string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{model}\n{text}")));

    // 每算完一批就存，中断后不用从头来。
    private void Append(IEnumerable<(string Key, float[] Vector)> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cacheFile))!);
        using var writer = new BinaryWriter(File.Open(cacheFile, FileMode.Append));
        foreach (var (key, vector) in items)
        {
            _cache[key] = vector;
            writer.Write(key);
            writer.Write(vector.Length);
            foreach (var value in vector) writer.Write(value);
        }
    }

    private static Dictionary<string, float[]> Read(string file)
    {
        Dictionary<string, float[]> cache = [];
        if (!File.Exists(file)) return cache;

        using var reader = new BinaryReader(File.OpenRead(file));
        try
        {
            while (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                var key = reader.ReadString();
                var vector = new float[reader.ReadInt32()];
                for (var i = 0; i < vector.Length; i++) vector[i] = reader.ReadSingle();
                cache[key] = vector;
            }
        }
        catch (EndOfStreamException)
        {
            throw new EmbeddingException($"{file} 不完整，可能是写到一半时中断了。请删除它，再重新运行");
        }
        return cache;
    }
}
