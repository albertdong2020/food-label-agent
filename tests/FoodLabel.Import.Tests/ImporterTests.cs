using System.Text.Json.Nodes;
using FoodLabel.Content;

namespace FoodLabel.Import.Tests;

public class ImporterTests
{
    private static readonly string ProductsFolder = FindProductsFolder();
    private static readonly IReadOnlyList<EntryToImport> AllEntries = EntrySource.Load(ProductsFolder);

    private readonly FakeContentful _contentful = new();
    private readonly ContentfulClient _client;
    private readonly Importer _importer;

    public ImporterTests()
    {
        _client = new ContentfulClient(new HttpClient(_contentful), "space1", "master", "secret-token", _ => Task.CompletedTask);
        _importer = new Importer(_client, AllEntries);
    }

    [Fact]
    public async Task Preview_shows_everything_and_writes_nothing()
    {
        var plan = await _importer.PlanAsync();

        Assert.Empty(plan.Problems);
        Assert.Equal(3, plan.Count(Importer.ContentTypes, Change.Create));
        Assert.Equal(130, plan.Count(Importer.Entries, Change.Create));
        Assert.Equal(0, _client.Writes);
        Assert.Equal(0, _contentful.Writes);
    }

    [Fact]
    public async Task Second_run_changes_nothing()
    {
        await _importer.ApplyAsync(await _importer.PlanAsync());
        Assert.Equal(2 * 133, _contentful.Writes); // 每条保存一次、发布一次

        var second = await _importer.PlanAsync();
        Assert.True(second.NothingToDo);
        await _importer.ApplyAsync(second);
        Assert.Equal(2 * 133, _contentful.Writes);
        Assert.Equal(130, _contentful.Data["entries"].Count);
    }

    [Fact]
    public async Task Only_the_changed_or_unpublished_entry_is_updated()
    {
        await _importer.ApplyAsync(await _importer.PlanAsync());
        _contentful.Data["entries"]["soup-01"]["fields"]!["sodiumMilligrams"]!["en-CA"] = 999;
        _contentful.Data["entries"]["soup-02"]["sys"]!.AsObject().Remove("publishedVersion");

        var plan = await _importer.PlanAsync();
        Assert.Equal(new[] { "soup-01", "soup-02" }, plan.Changes.Where(c => c.Change == Change.Update).Select(c => c.Id));

        await _importer.ApplyAsync(plan);
        Assert.True((await _importer.PlanAsync()).NothingToDo);
    }

    [Fact]
    public async Task Interrupted_import_can_continue()
    {
        var plan = await _importer.PlanAsync();
        var saved = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _importer.ApplyAsync(plan, _ => { if (++saved == 50) throw new OperationCanceledException(); }));

        var rest = await _importer.PlanAsync();
        Assert.Equal(133 - 50, rest.Changes.Count(c => c.Change == Change.Create));
        await _importer.ApplyAsync(rest);
        Assert.True((await _importer.PlanAsync()).NothingToDo);
    }

    [Fact]
    public async Task Refuses_a_space_that_belongs_to_something_else()
    {
        _contentful.Data["content_types"]["blogPost"] = new JsonObject { ["sys"] = new JsonObject { ["id"] = "blogPost", ["version"] = 1 } };

        var plan = await _importer.PlanAsync();

        Assert.Contains("blogPost", Assert.Single(plan.Problems));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _importer.ApplyAsync(plan));
        Assert.Equal(0, _contentful.Writes);
    }

    [Fact]
    public async Task Checks_the_locales()
    {
        _contentful.Locales[1]!["fallbackCode"] = "en-CA";
        Assert.Contains("fallback", Assert.Single((await _importer.PlanAsync()).Problems));

        _contentful.Locales = [new JsonObject { ["code"] = "en-US", ["default"] = true }];
        Assert.Equal(2, (await _importer.PlanAsync()).Problems.Count);
    }

    [Fact]
    public async Task Extra_entries_are_reported_and_kept()
    {
        await _importer.ApplyAsync(await _importer.PlanAsync());
        var extra = _contentful.Data["entries"]["soup-01"].DeepClone().AsObject();
        extra["sys"]!["id"] = "my-note";
        _contentful.Data["entries"]["my-note"] = extra;

        var plan = await _importer.PlanAsync();
        Assert.Equal("my-note", Assert.Single(plan.ExtraEntries));
        await _importer.ApplyAsync(plan);
        Assert.True(_contentful.Data["entries"].ContainsKey("my-note"));
    }

    [Fact]
    public async Task Waits_and_retries_when_rate_limited()
    {
        _contentful.RateLimitedRequests = 3;
        Assert.Equal("Demo space", await _client.GetSpaceNameAsync());
    }

    [Fact]
    public async Task Errors_do_not_reveal_the_token()
    {
        var client = new ContentfulClient(new HttpClient(_contentful), "space1", "master", "wrong-token");
        var error = await Assert.ThrowsAsync<ContentfulException>(() => client.GetSpaceNameAsync());

        Assert.Contains("401", error.Message);
        Assert.DoesNotContain("wrong-token", error.ToString());
    }

    [Fact]
    public void Answers_are_never_part_of_an_entry()
    {
        // 每条 entry 只有 content type 里定义的字段，答案文件的字段（errors、why 等）都不在里面。
        var allowed = ContentModel.All.ToDictionary(t => t.Id, t => t.Fields.Select(f => f.Id).ToHashSet());

        Assert.All(AllEntries, e => Assert.All(e.Fields, f => Assert.True(allowed[e.ContentTypeId].Contains(f.Key), $"{e.Id}/{f.Key}")));
        Assert.DoesNotContain("errors", allowed.Values.SelectMany(f => f));
    }

    [Fact]
    public void Text_fits_the_contentful_limit()
    {
        // Contentful 的 Symbol（Short text）最多 256 个字符。
        var symbols = ContentModel.All.SelectMany(t => t.Fields.Where(f => f.Kind == FieldKind.Symbol).Select(f => (t.Id, f.Id))).ToHashSet();

        Assert.All(
            from e in AllEntries
            from f in e.Fields
            where symbols.Contains((e.ContentTypeId, f.Key))
            from v in f.Value!.AsObject()
            select (e.Id, f.Key, Text: (string)v.Value!),
            x => Assert.True(x.Text.Length <= 256, $"{x.Id}/{x.Key} 太长"));
    }

    private static string FindProductsFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var folder = Path.Combine(dir.FullName, "data", "products");
            if (Directory.Exists(folder)) return folder;
        }
        throw new DirectoryNotFoundException("找不到 data/products");
    }
}
