using System.Text.Json.Nodes;
using FoodLabel.Content;

namespace FoodLabel.McpServer.Proposals;

/// <summary>批准以后写到哪里。只有"读一条"和"存草稿"，没有发布。</summary>
public interface IEntryStore
{
    Task<JsonObject> GetAsync(string id);

    /// <param name="existing">刚读到的内容，用它的版本号防止盖掉别人的修改。</param>
    /// <param name="fields">全部字段，整条替换。</param>
    Task<JsonObject> SaveDraftAsync(JsonObject existing, JsonObject fields);
}

/// <summary>真正的 Contentful。只给 Albert 用。</summary>
public sealed class ContentfulEntryStore(ContentfulClient client) : IEntryStore
{
    public Task<JsonObject> GetAsync(string id) => client.GetEntryAsync(id);

    public Task<JsonObject> SaveDraftAsync(JsonObject existing, JsonObject fields) => client.SaveDraftAsync(existing, fields);
}
