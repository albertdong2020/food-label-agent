using System.Net;
using System.Text.Json.Nodes;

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
