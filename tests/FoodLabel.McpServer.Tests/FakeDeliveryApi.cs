using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FoodLabel.Content;

namespace FoodLabel.McpServer.Tests;

/// <summary>假的 Content Delivery API，内容就是导入程序写进 Contentful 的那些 entry。</summary>
public sealed class FakeDeliveryApi : HttpMessageHandler
{
    private readonly IReadOnlyList<EntryToImport> _entries = EntrySource.Load(Path.Combine(McpServerFixture.Root, "data", "products"));

    public int Requests;
    /// <summary>怎么坏掉。null 就是正常。</summary>
    public Func<HttpResponseMessage>? Broken { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Requests);
        if (Broken is { } broken) return Task.FromResult(broken());
        if (request.Headers.Authorization?.ToString() != "Bearer secret-delivery-token")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
        if (query["locale"] != "*" || request.RequestUri.Host != "cdn.contentful.com") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));

        var items = _entries.Skip(int.Parse(query["skip"]!)).Take(int.Parse(query["limit"]!)).Select(e => (JsonNode)new JsonObject
        {
            ["sys"] = new JsonObject { ["id"] = e.Id, ["revision"] = FakeManagementApi.Revision, ["contentType"] = new JsonObject { ["sys"] = new JsonObject { ["id"] = e.ContentTypeId } } },
            ["fields"] = e.Fields.DeepClone()
        });
        var body = new JsonObject { ["total"] = _entries.Count, ["items"] = new JsonArray(items.ToArray()) };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8) });
    }
}
