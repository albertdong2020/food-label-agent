using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FoodLabel.McpServer.Visitors;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace FoodLabel.McpServer.Tests;

/// <summary>页面要用的公开资料，和每个回答都带的安全设置。</summary>
public sealed class PageTests : BrowserTests
{
    [Fact]
    public async Task The_catalog_has_what_the_form_needs_and_no_credential_is_asked()
    {
        var catalog = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/catalog", null, null, null));
        Assert.Equal(McpServerFixture.Files.Count, catalog["products"]!.AsArray().Count);
        var soup = catalog["products"]!.AsArray().Single(p => (string)p!["id"]! == "soup-08")!;
        Assert.Equal(("250 mL", 120m, 118m), ((string)soup["serving"]!, (decimal)soup["current"]!["sodiumMilligrams"]!, (decimal)soup["current"]!["unroundedSodiumMilligrams"]!));
        Assert.Contains("Canola oil", soup["ingredients"]!.AsArray().Select(i => (string)i!));
        Assert.Equal(["sodium-up", "new-ingredient", "nothing-affected"], catalog["notices"]!.AsArray().Select(n => (string)n!["id"]!));
        Assert.Contains(catalog["ingredients"]!.AsArray(), i => (string)i!["id"]! == "whey");
    }

    /// <summary>报告和建议里只有编号，页面靠这个显示名称。</summary>
    [Fact]
    public async Task Every_entry_has_a_name()
    {
        var names = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/catalog", null, null, null)))["entries"]!.AsObject();
        var ids = McpServerFixture.Files.SelectMany(f => f.Pages.Select(p => p.Id).Concat(f.Promos.Select(p => p.Id)).Append(f.Product.Id)).ToList();
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace((string?)names[id])));
        Assert.Equal("Recipe: Vegetable soup with rice", (string)names["soup-08-recipe"]!);
        Assert.DoesNotContain(names, n => ((string)n.Value!).StartsWith("Promotion")); // 有新的渠道时要加名称
    }

    /// <summary>线上读不到 Contentful：用带上的一份并说明，照样能运行；恢复以后换回来。</summary>
    [Theory]
    [InlineData("status")]
    [InlineData("connection")]
    [InlineData("timeout")]
    [InlineData("not json")]
    public async Task Visitors_get_a_saved_copy_when_Contentful_cannot_be_reached(string how)
    {
        await using var server = new McpServerFixture { PublicPorts = (0, 5190) };
        server.Contentful.Broken = () => how switch
        {
            "status" => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            "connection" => throw new HttpRequestException("no connection"),
            "timeout" => throw new TaskCanceledException("too slow"),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") }
        };
        var store = server.Services.GetRequiredService<IProductStore>();
        var backup = await store.GetCatalogAsync(CancellationToken.None);
        Assert.True(backup.IsBackup);
        Assert.Equal(1, server.Contentful.Requests);
        await store.GetCatalogAsync(CancellationToken.None);
        Assert.Equal(1, server.Contentful.Requests); // 一分钟内不再去等

        server.Contentful.Broken = null;
        server.Time.Ahead += TimeSpan.FromMinutes(2);
        var real = await store.GetCatalogAsync(CancellationToken.None);
        Assert.False(real.IsBackup);
        // 两份内容相同，否则备用的那份会给出别的结果。
        Assert.Equal(real.Entries.Keys.Order(), backup.Entries.Keys.Order());
        Assert.All(real.Entries.Values, e => Assert.True(JsonNode.DeepEquals(e.Fields, backup.Entries[e.Id].Fields), e.Id));

        // 读到过，就用上次读到的，不说是备用的。
        server.Contentful.Broken = () => throw new HttpRequestException("no connection");
        server.Time.Ahead += TimeSpan.FromMinutes(6);
        Assert.Same(real, await store.GetCatalogAsync(CancellationToken.None));
    }

    /// <summary>本机的建议会写进真正的 Contentful，所以不能用旧的内容。</summary>
    [Fact]
    public async Task Without_the_public_settings_there_is_no_saved_copy()
    {
        Server.Contentful.Broken = () => throw new HttpRequestException("no connection");
        await Assert.ThrowsAsync<HttpRequestException>(() => Server.Services.GetRequiredService<IProductStore>().GetCatalogAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Health_says_when_the_agent_cannot_be_reached()
    {
        using var server = Server.WithWebHostBuilder(b => b.UseSetting("Agent:Url", "http://127.0.0.1:1"));
        var health = await JsonAsync(await server.CreateClient().GetAsync("/api/health"));
        Assert.NotNull(health["startedAt"]);
        Assert.Null(health["agentStartedAt"]);
    }

    /// <summary>跑 eval 时读本机文件夹，提不了建议。要在开始前就说明，不能花了 token 才失败。</summary>
    [Fact]
    public async Task With_products_from_a_folder_a_run_is_refused_before_it_starts()
    {
        using var server = Server.WithWebHostBuilder(b => b.UseSetting("Content:Folder", "data/products"));
        var http = server.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Site) });
        http.DefaultRequestHeaders.Add("Origin", Site);
        http.DefaultRequestHeaders.Add(VisitorEndpoints.CsrfHeader, (string)(await JsonAsync(await http.PostAsync("/api/visitor", null)))["csrfToken"]!);
        var body = new { product = "soup-08", changes = new { sodiumMilligrams = 380, unroundedSodiumMilligrams = 382 }, confirmed = true };
        var answer = await JsonAsync(await http.PostAsJsonAsync("/api/runs", body), HttpStatusCode.ServiceUnavailable);
        Assert.Contains("Content:Folder", (string)answer["problem"]!);
        Assert.Empty(Server.Agent.Tasks);
    }

    [Fact]
    public async Task A_product_has_its_label_pages_and_promotions_and_needs_no_session()
    {
        var view = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/products/soup-08", null, null, null));
        Assert.Equal(("Low in sodium", "Faible teneur en sodium"), ((string)view["published"]!["product"]!["frontClaims"]!["en-CA"]![0]!, (string)view["published"]!["product"]!["frontClaims"]!["fr-CA"]![0]!));
        Assert.Equal(["soup-08-page", "soup-08-recipe"], view["published"]!["pages"]!.AsArray().Select(p => (string)p!["id"]!));
        Assert.Equal(["soup-08-promo"], view["published"]!["promos"]!.AsArray().Select(p => (string)p!["id"]!));
        Assert.Null(view["yours"]);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/products/soup-99", null, null, null)).StatusCode);
    }

    [Theory]
    [InlineData("/products/", "products")]
    [InlineData("/products/soup-08", "products")]
    [InlineData("/products/soup-08/", "products")]
    [InlineData("/", "home")]
    [InlineData("/products/soup-08/x", null)]
    [InlineData("/products/x.js", null)]
    public async Task Every_product_address_opens_the_product_page(string path, string? expected)
    {
        var root = Directory.CreateTempSubdirectory("web-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "products"));
        await File.WriteAllTextAsync(Path.Combine(root, "index.html"), "home");
        await File.WriteAllTextAsync(Path.Combine(root, "products", "index.html"), "products");
        using (var server = Server.WithWebHostBuilder(b => b.UseEnvironment("Production").UseWebRoot(root)))
        {
            var response = await server.CreateClient().GetAsync(path);
            Assert.Equal(expected is null ? HttpStatusCode.NotFound : HttpStatusCode.OK, response.StatusCode);
            if (expected is not null) Assert.Equal(expected, await response.Content.ReadAsStringAsync());
        }
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task Only_scripts_of_this_site_can_run()
    {
        var response = await SendAsync(HttpMethod.Get, "/api/catalog", null, null, null);
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", policy);
        Assert.DoesNotContain("unsafe", policy);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
