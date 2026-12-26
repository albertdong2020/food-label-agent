using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FoodLabel.Content;

namespace FoodLabel.McpServer.Tests;

/// <summary>假的 Content Management API：每个条目都已发布过一次，版本号按官方的规则增加。</summary>
public sealed class FakeManagementApi : HttpMessageHandler
{
    public const string Token = "secret-management-token";
    public const int Revision = 1;
    private const string Entries = "/spaces/space1/environments/master/entries/";

    public readonly Dictionary<string, JsonObject> Data =
        EntrySource.Load(Path.Combine(McpServerFixture.Root, "data", "products")).ToDictionary(e => e.Id, e => new JsonObject
        {
            ["metadata"] = new JsonObject { ["tags"] = new JsonArray("keep-me") },
            ["sys"] = new JsonObject
            {
                ["id"] = e.Id, ["version"] = 2, ["publishedVersion"] = 1, ["publishedCounter"] = Revision,
                ["contentType"] = new JsonObject { ["sys"] = new JsonObject { ["id"] = e.ContentTypeId } }
            },
            ["fields"] = e.Fields.DeepClone()
        });

    public int Writes;

    /// <summary>写入时先执行这个，用来模拟断线，或者别人同时在改。</summary>
    public Func<HttpResponseMessage?>? BeforeWrite;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization?.ToString() != $"Bearer {Token}") return Reply(HttpStatusCode.Unauthorized, []);

        // 只认"读一条"和"存一条"。发布的地址是 .../published，会找不到，返回 404。
        var entry = Data.GetValueOrDefault(request.RequestUri!.AbsolutePath[Entries.Length..]);
        if (entry is null) return Reply(HttpStatusCode.NotFound, []);
        if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, entry);
        if (request.Method != HttpMethod.Put) return Reply(HttpStatusCode.MethodNotAllowed, []);

        if (BeforeWrite?.Invoke() is { } failure) return failure;
        if (request.Headers.GetValues("X-Contentful-Version").Single() != entry["sys"]!["version"]!.ToString()) return Reply(HttpStatusCode.Conflict, []);

        // 整条替换：没有带上的字段和标签就没有了。
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
        entry["fields"] = body["fields"]!.DeepClone();
        entry["metadata"] = body["metadata"]?.DeepClone();
        EditByOther(entry);
        Writes++;
        return Reply(HttpStatusCode.OK, entry);
    }

    public static void EditByOther(JsonObject entry) => entry["sys"]!["version"] = (int)entry["sys"]!["version"]! + 1;

    public static void Publish(JsonObject entry)
    {
        var sys = entry["sys"]!;
        sys["publishedVersion"] = (int)sys["version"]!;
        sys["version"] = (int)sys["version"]! + 1;
        sys["publishedCounter"] = (int)sys["publishedCounter"]! + 1;
    }

    public static HttpResponseMessage Reply(HttpStatusCode status, JsonObject body) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8) };
}
