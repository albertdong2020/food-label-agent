using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace FoodLabel.Import.Tests;

/// <summary>内存里的 Contentful，按官方接口的规则回应，测试不用联网。</summary>
internal sealed class FakeContentful : HttpMessageHandler
{
    private const string Environment = "/spaces/space1/environments/master/";

    public readonly Dictionary<string, SortedDictionary<string, JsonObject>> Data = new()
    {
        ["content_types"] = new(StringComparer.Ordinal), ["entries"] = new(StringComparer.Ordinal)
    };

    public JsonArray Locales =
    [
        new JsonObject { ["code"] = "en-CA", ["default"] = true, ["fallbackCode"] = null },
        new JsonObject { ["code"] = "fr-CA", ["default"] = false, ["fallbackCode"] = null }
    ];

    public int Writes;
    public int RateLimitedRequests;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization?.Parameter != "secret-token") return Reply(HttpStatusCode.Unauthorized, []);
        if (RateLimitedRequests > 0)
        {
            RateLimitedRequests--;
            var limited = Reply(HttpStatusCode.TooManyRequests, []);
            limited.Headers.Add("X-Contentful-RateLimit-Reset", "1");
            return limited;
        }

        var path = request.RequestUri!.AbsolutePath;
        if (path == "/spaces/space1") return Reply(HttpStatusCode.OK, new() { ["name"] = "Demo space" });

        var parts = path[Environment.Length..].Split('/');
        if (request.Method == HttpMethod.Get)
        {
            var items = parts[0] == "locales" ? Locales.Select(l => l!) : Data[parts[0]].Values;
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var page = items.Skip(int.Parse(query["skip"]!)).Take(int.Parse(query["limit"]!)).Select(i => i.DeepClone()).ToArray();
            return Reply(HttpStatusCode.OK, new() { ["total"] = items.Count(), ["items"] = new JsonArray(page) });
        }

        Writes++;
        var store = Data[parts[0]];
        var current = store.GetValueOrDefault(parts[1]);
        var sentVersion = request.Headers.TryGetValues("X-Contentful-Version", out var v) ? int.Parse(v.Single()) : (int?)null;
        if (sentVersion != (int?)current?["sys"]!["version"]) return Reply(HttpStatusCode.Conflict, []);

        if (parts.Length == 3) // .../published
        {
            current!["sys"]!["publishedVersion"] = sentVersion;
            current["sys"]!["version"] = sentVersion + 1;
            return Reply(HttpStatusCode.OK, current);
        }

        var saved = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
        saved["sys"] = new JsonObject { ["id"] = parts[1], ["version"] = (sentVersion ?? 0) + 1 };
        if (current?["sys"]!["publishedVersion"] is { } published) saved["sys"]!["publishedVersion"] = (int)published;

        if (parts[0] == "entries")
        {
            // 关联的 content type 和条目必须已经存在。
            var type = request.Headers.TryGetValues("X-Contentful-Content-Type", out var t) ? t.Single() : "";
            if (!Data["content_types"].ContainsKey(type)) return Reply(HttpStatusCode.UnprocessableEntity, []);
            if (LinkedIds(saved["fields"]).Any(id => !store.ContainsKey(id))) return Reply(HttpStatusCode.UnprocessableEntity, []);
            saved["sys"]!["contentType"] = new JsonObject { ["sys"] = new JsonObject { ["id"] = type } };
        }
        else
        {
            // 真的 Contentful 会给每个字段补上默认值。
            foreach (var field in saved["fields"]!.AsArray()) { field!["disabled"] = false; field["omitted"] = false; }
        }
        store[parts[1]] = saved;
        return Reply(current is null ? HttpStatusCode.Created : HttpStatusCode.OK, saved);
    }

    private static IEnumerable<string> LinkedIds(JsonNode? node) => node switch
    {
        JsonObject o when (string?)(o["sys"] as JsonObject)?["type"] == "Link" => [(string)o["sys"]!["id"]!],
        JsonObject o => o.SelectMany(p => LinkedIds(p.Value)),
        JsonArray a => a.SelectMany(LinkedIds),
        _ => []
    };

    private static HttpResponseMessage Reply(HttpStatusCode status, JsonObject body) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8) };
}
