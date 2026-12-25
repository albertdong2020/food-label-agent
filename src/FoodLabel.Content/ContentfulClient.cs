using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace FoodLabel.Content;

public sealed class ContentfulException(HttpStatusCode statusCode, string message) : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

/// <summary>Content Management API 里用得到的几个接口。</summary>
public sealed class ContentfulClient
{
    private const string MediaType = "application/vnd.contentful.management.v1+json";
    private const int MaxAttempts = 6;

    private readonly HttpClient _http;
    private readonly string _space;
    private readonly string _environment;
    private readonly Func<TimeSpan, Task> _wait;

    /// <summary>成功的写入次数，用来确认预览时真的没有写。</summary>
    public int Writes { get; private set; }

    public ContentfulClient(HttpClient http, string spaceId, string environmentId, string token, Func<TimeSpan, Task>? wait = null)
    {
        _http = http;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _space = $"https://api.contentful.com/spaces/{Uri.EscapeDataString(spaceId)}";
        _environment = $"{_space}/environments/{Uri.EscapeDataString(environmentId)}";
        _wait = wait ?? Task.Delay;
    }

    public async Task<string> GetSpaceNameAsync() => (string)(await SendAsync(HttpMethod.Get, _space))["name"]!;

    /// <param name="collection">locales、content_types 或 entries。</param>
    public async Task<IReadOnlyList<JsonObject>> GetAllAsync(string collection)
    {
        const int pageSize = 100;
        // 内容较多，要分页读，所以固定排序，免得漏读或重复读。
        var order = collection == "entries" ? "&order=sys.id" : "";
        List<JsonObject> all = [];
        while (true)
        {
            var page = await SendAsync(HttpMethod.Get, $"{_environment}/{collection}?limit={pageSize}&skip={all.Count}{order}");
            var items = page["items"]!.AsArray();
            all.AddRange(items.Select(i => i!.DeepClone().AsObject()));
            if (items.Count == 0 || all.Count >= (int)page["total"]!) return all;
        }
    }

    /// <summary>新建或更新，然后发布。</summary>
    /// <param name="existing">现在的内容；null 表示新建。</param>
    public async Task SaveAndPublishAsync(string collection, string id, JsonObject body, JsonObject? existing, string? contentTypeId = null)
    {
        var url = $"{_environment}/{collection}/{Uri.EscapeDataString(id)}";
        var saved = await SendAsync(HttpMethod.Put, url, body, Version(existing), contentTypeId);
        await SendAsync(HttpMethod.Put, $"{url}/published", version: Version(saved));
    }

    public Task<JsonObject> GetEntryAsync(string id) => SendAsync(HttpMethod.Get, EntryUrl(id));

    /// <summary>只存为草稿，不发布。已发布的版本不受影响。</summary>
    /// <param name="existing">刚读到的内容，用它的版本号防止盖掉别人的修改。</param>
    /// <param name="fields">全部字段。Contentful 是整条替换，漏掉的字段会被删除。</param>
    public Task<JsonObject> SaveDraftAsync(JsonObject existing, JsonObject fields)
    {
        var body = new JsonObject { ["fields"] = fields.DeepClone() };
        if (existing["metadata"] is { } metadata) body["metadata"] = metadata.DeepClone();
        return SendAsync(HttpMethod.Put, EntryUrl((string)existing["sys"]!["id"]!), body, Version(existing));
    }

    private string EntryUrl(string id) => $"{_environment}/entries/{Uri.EscapeDataString(id)}";

    /// <summary>发布时版本号会加 1，所以"没有未发布的修改"就是 version = publishedVersion + 1。</summary>
    public static bool IsPublished(JsonObject resource) =>
        resource["sys"]!["publishedVersion"] is { } published && Version(resource) == (int)published + 1;

    private static int? Version(JsonObject? resource) => (int?)resource?["sys"]?["version"];

    private async Task<JsonObject> SendAsync(HttpMethod method, string url, JsonObject? body = null, int? version = null, string? contentTypeId = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            // HttpRequestMessage 不能重复发送，所以每次重试都要新建。
            using var request = new HttpRequestMessage(method, url);
            // 带上读到的版本号：如果这期间有人改过，Contentful 会拒绝，不会盖掉别人的修改。
            if (version is not null) request.Headers.Add("X-Contentful-Version", version.ToString());
            if (contentTypeId is not null) request.Headers.Add("X-Contentful-Content-Type", contentTypeId);
            if (body is not null)
            {
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(MediaType);
            }

            using var response = await _http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode)
            {
                if (method != HttpMethod.Get) Writes++;
                return JsonNode.Parse(text)!.AsObject();
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                await _wait(RetryDelay(response, attempt));
                continue;
            }

            throw new ContentfulException(response.StatusCode, $"{method} {new Uri(url).AbsolutePath} 失败：{(int)response.StatusCode}\n{text}");
        }
    }

    private static TimeSpan RetryDelay(HttpResponseMessage response, int attempt) =>
        response.Headers.TryGetValues("X-Contentful-RateLimit-Reset", out var values)
        && int.TryParse(values.FirstOrDefault(), out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.FromSeconds(attempt);
}
