using System.Net;
using System.Text.Json.Nodes;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Visitors;
using FoodLabel.Rules;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;

namespace FoodLabel.McpServer.Tests;

/// <summary>第 7 阶段的通过标准 9：线上只有 Albert 登录后能写 Contentful。登录和 Contentful 是假的，检查登录的代码是真的。</summary>
public sealed class OwnerTests : BrowserTests
{
    private const string Page = "soup-01-page";
    private readonly FakeMicrosoft _microsoft = new();

    public OwnerTests() => Server = NewServer();

    private McpServerFixture NewServer(string? folder = null) => folder is null
        ? new() { PublicPorts = (0, 5190), Microsoft = _microsoft }
        : new() { PublicPorts = (0, 5190), Microsoft = _microsoft, ProposalFolder = folder };

    private ProposalService Real => Server.Services.GetRequiredService<OwnerSessions>().Workspace.Proposals;

    // ---- 正常的情况 ----

    [Fact]
    public async Task Albert_signs_in_and_approving_saves_one_field_as_a_draft_that_can_be_undone()
    {
        var response = await SignInAsync(nonce => _microsoft.Token(nonce));
        Assert.Equal("/", response.Headers.Location!.ToString());
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(OwnerSignIn.CookieName)).ToLowerInvariant();
        foreach (var part in new[] { "secure", "httponly", "samesite=strict", "path=/", "max-age=7200" }) Assert.Contains(part, cookie);

        var albert = await OwnerAsync(response);
        var session = await JsonAsync(await SendAsync(albert, HttpMethod.Get, "/api/visitor"));
        Assert.True((bool)session["isOwner"]!);
        Assert.Equal("https://app.contentful.com/spaces/space1/environments/master/entries/", (string)session["contentUrl"]!);

        var before = Server.Management.Data[Page].DeepClone();
        var id = await ProposeAsync();
        Assert.Equal(0, Server.Management.Writes);
        var approved = await SuccessAsync(albert, id, "approve");
        Assert.Equal(["body (en-CA)"], approved["changedFields"]!.AsArray().Select(f => (string)f!));

        var after = Server.Management.Data[Page];
        Assert.Equal(1, Server.Management.Writes);
        Assert.Equal(NewBody, (string)after["fields"]!["body"]!["en-CA"]!);
        Assert.Equal((string)before["fields"]!["body"]!["fr-CA"]!, (string)after["fields"]!["body"]!["fr-CA"]!);
        Assert.Equal((int)before["sys"]!["publishedVersion"]!, (int)after["sys"]!["publishedVersion"]!); // 没有发布
        var view = await JsonAsync(await SendAsync(albert, HttpMethod.Get, "/api/products/soup-01"));
        Assert.Equal(NewBody, (string)view["yours"]!["pages"]!.AsArray().Single(p => (string)p!["id"]! == Page)!["body"]!["en-CA"]!);
        Assert.Equal("Undone", (string)(await SuccessAsync(albert, id, "undo"))["status"]!);
        Assert.True(JsonNode.DeepEquals(before["fields"], Server.Management.Data[Page]["fields"]));
    }

    [Fact]
    public async Task A_draft_can_be_undone_after_a_restart_and_open_suggestions_are_cancelled()
    {
        var albert = await OwnerAsync();
        var (approved, open) = (await ProposeAsync(), await ProposeAsync("title", "Smooth tomato soup"));
        await SuccessAsync(albert, approved, "approve");

        await using var again = NewServer(Server.ProposalFolder);
        again.Management.Data[Page] = Server.Management.Data[Page].DeepClone().AsObject();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/visitor", albert.Cookie, null, Site, server: again)).StatusCode); // 要重新登录

        var next = await OwnerAsync(await SignInAsync(n => _microsoft.Token(n), server: again), again);
        var all = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/proposals", next.Cookie, next.Csrf, Site, server: again))).AsArray();
        Assert.Equal("Outdated", (string)all.Single(p => (string)p!["id"]! == open)!["status"]!);
        Assert.Equal("Undone", (string)(await JsonAsync(await SendAsync(HttpMethod.Post, $"/api/proposals/{approved}/undo", next.Cookie, next.Csrf, Site, server: again)))["status"]!);
        Assert.Contains("low in sodium", (string)again.Management.Data[Page]["fields"]!["body"]!["en-CA"]!);
    }

    // ---- 标准 9：谁都不能冒充 ----

    [Theory]
    [InlineData("nobody")]
    [InlineData("visitor")]
    [InlineData("invented cookie")]
    [InlineData("visitor cookie under the owner name")]
    [InlineData("owner cookie under the visitor name")]
    [InlineData("headers of App Service")]
    [InlineData("other site")]
    [InlineData("no csrf token")]
    [InlineData("csrf token of a visitor")]
    [InlineData("signed out")]
    [InlineData("expired")]
    public async Task Nobody_else_can_write_to_Contentful(string who)
    {
        var (albert, anna) = (await OwnerAsync(), await StartAsync());
        var id = await ProposeAsync();
        var secret = albert.Cookie.Split('=', 2)[1];
        var (cookie, csrf, origin) = ((string?)albert.Cookie, (string?)albert.Csrf, Site);
        switch (who)
        {
            case "nobody": (cookie, csrf) = (null, null); break;
            case "visitor": (cookie, csrf) = (anna.Cookie, anna.Csrf); break;
            case "invented cookie": cookie = $"{OwnerSignIn.CookieName}={secret.Split('.')[0]}.{new string('A', 64)}"; break;
            case "visitor cookie under the owner name": (cookie, csrf) = ($"{OwnerSignIn.CookieName}={anna.Cookie.Split('=', 2)[1]}", anna.Csrf); break;
            case "owner cookie under the visitor name": cookie = $"{VisitorEndpoints.CookieName}={secret}"; break;
            case "other site": origin = "https://evil.example"; break;
            case "no csrf token": csrf = null; break;
            case "csrf token of a visitor": csrf = anna.Csrf; break;
            case "signed out": Assert.Equal(HttpStatusCode.OK, (await SendAsync(albert, HttpMethod.Post, "/api/owner/sign-out")).StatusCode); break;
            case "expired": Server.Time.Ahead = VisitorRegistry.Lifetime; break;
        }
        foreach (var action in new[] { "approve", "reject", "undo" })
        {
            HttpResponseMessage response;
            if (who == "headers of App Service")
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"/api/proposals/{id}/{action}");
                foreach (var (name, value) in new[] { ("X-MS-CLIENT-PRINCIPAL-ID", FakeMicrosoft.Albert), ("X-MS-CLIENT-PRINCIPAL", "e30="), ("X-MS-TOKEN-AAD-ID-TOKEN", _microsoft.Token(null)), ("Authorization", $"Bearer {_microsoft.Token(null)}"), ("Origin", Site), (VisitorEndpoints.CsrfHeader, albert.Csrf) })
                    request.Headers.Add(name, value);
                response = await Client(Server).SendAsync(request);
            }
            else response = await SendAsync(HttpMethod.Post, $"/api/proposals/{id}/{action}", cookie, csrf, origin);
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
        }
        foreach (var old in new[] { $"/approvals/{id}/approve", $"/company-rules/{id}/approve" })
            Assert.Equal(HttpStatusCode.NotFound, (await Server.DecideOldAsync(old)).StatusCode);
        Assert.Equal(0, Server.Management.Writes);
        Assert.Equal(ProposalStatus.Pending, Real.Find(Guid.Parse(id))!.Status);
    }

    [Theory]
    [InlineData("other account", "not-owner")]
    [InlineData("other tenant", "not-owner")]
    [InlineData("other key", "failed")]
    [InlineData("other issuer", "failed")]
    [InlineData("other application", "failed")]
    [InlineData("expired", "failed")]
    [InlineData("other nonce", "failed")]
    [InlineData("no nonce", "failed")]
    [InlineData("not a token", "failed")]
    [InlineData("no cookies", "failed")]
    public async Task A_sign_in_that_is_not_right_gives_nothing(string wrong, string expected)
    {
        var other = Guid.NewGuid().ToString();
        var response = await SignInAsync(nonce => wrong switch
        {
            "other account" => _microsoft.Token(nonce, account: other),
            "other tenant" => _microsoft.Token(nonce, tenant: other),
            "other key" => _microsoft.Token(nonce, key: FakeMicrosoft.NewKey()),
            "other issuer" => _microsoft.Token(nonce, issuer: $"https://login.microsoftonline.com/{other}/v2.0"),
            "other application" => _microsoft.Token(nonce, audience: other),
            "expired" => _microsoft.Token(nonce, minutes: -30),
            "other nonce" => _microsoft.Token("x"),
            "no nonce" => _microsoft.Token(null),
            "not a token" => "x.y.z",
            _ => _microsoft.Token(nonce)
        }, withCookies: wrong != "no cookies");
        Assert.Equal($"/?sign-in={expected}", response.Headers.Location!.ToString());
        Assert.DoesNotContain(Cookies(response), c => c.StartsWith(OwnerSignIn.CookieName));
        Assert.Equal(0, Server.Services.GetRequiredService<OwnerSessions>().Sessions.Count);
    }

    /// <summary>归属在开始时固定：登录前后的建议互相看不到。登录过期后也不会悄悄变回访客。</summary>
    [Fact]
    public async Task What_a_visitor_started_never_becomes_real()
    {
        var anna = await StartAsync();
        var albert = await OwnerAsync();
        var both = $"{anna.Cookie}; {albert.Cookie}"; // 同一个浏览器里两个 cookie 都有
        var id = await ProposeAsync();
        Assert.Equal(id, (string)Assert.Single((await JsonAsync(await SendAsync(HttpMethod.Get, "/api/proposals", both, null, Site))).AsArray())!["id"]!);
        Assert.Empty(await ProposalsAsync(anna));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/proposals/{id}/approve", both, anna.Csrf, Site)).StatusCode); // 登录前打开的页面

        Server.Time.Ahead = VisitorRegistry.Lifetime - TimeSpan.FromSeconds(1);
        Server.Services.GetRequiredService<OwnerSessions>().Sessions.Remove(Guid.ParseExact(albert.Id, "N"));
        var ended = await SendAsync(HttpMethod.Get, "/api/visitor", both, null, Site);
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Contains(Cookies(ended), c => c.StartsWith($"{OwnerSignIn.CookieName}=;"));
        Assert.False((bool)(await JsonAsync(await SendAsync(HttpMethod.Post, "/api/visitor", both, null, Site)))["isOwner"]!);
        Assert.Equal(0, Server.Management.Writes);
    }

    [Fact]
    public async Task Tools_without_a_run_never_use_the_real_data() // 本机可以，线上不行
    {
        await OwnerAsync();
        Assert.Null(Server.Services.GetService<MainWorkspace>());
        Assert.Throws<McpException>(() => Server.Services.GetRequiredService<CurrentWorkspace>().Get());
    }

    [Fact]
    public async Task Albert_cannot_start_a_run_on_the_saved_copy()
    {
        Server.Contentful.Broken = () => throw new HttpRequestException("no connection");
        var body = new { product = "soup-08", changes = new { sodiumMilligrams = 380, unroundedSodiumMilligrams = 382 }, confirmed = true };
        var refused = await JsonAsync(await SendAsync(await OwnerAsync(), HttpMethod.Post, "/api/runs", body), HttpStatusCode.ServiceUnavailable);
        Assert.Contains("saved copy", (string)refused["problem"]!);
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(await StartAsync(), HttpMethod.Post, "/api/runs", body)).StatusCode);
    }

    [Fact]
    public async Task Without_the_settings_there_is_no_sign_in()
    {
        await using var server = new McpServerFixture { PublicPorts = (0, 5190) };
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, OwnerSignIn.SignInPath, null, null, null, server: server)).StatusCode);
        Assert.False((bool)(await JsonAsync(await SendAsync(HttpMethod.Get, "/api/catalog", null, null, null, server: server)))["hasSignIn"]!);
        Assert.True((bool)(await JsonAsync(await SendAsync(HttpMethod.Get, "/api/catalog", null, null, null)))["hasSignIn"]!);
    }

    [Fact]
    public async Task Nothing_secret_is_logged_or_saved()
    {
        string? token = null;
        var albert = await OwnerAsync(await SignInAsync(nonce => token = _microsoft.Token(nonce)));
        await SuccessAsync(albert, await ProposeAsync(), "approve");
        var texts = Directory.GetFiles(Server.ProposalFolder, "*", SearchOption.AllDirectories).Select(File.ReadAllText).Append(Server.Logs.Text).ToList();
        foreach (var secret in (string[])[token!, token!.Split('.')[2], albert.Cookie.Split('.')[1], albert.Csrf, FakeManagementApi.Token, "secret-delivery-token"])
            Assert.All(texts, t => Assert.DoesNotContain(secret, t));
        Assert.Contains("Ephemeral", Server.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().GetType().Name);
    }

    // ---- 帮手 ----

    private static HttpClient Client(McpServerFixture server) =>
        server.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Site), HandleCookies = false, AllowAutoRedirect = false });

    private static IEnumerable<string> Cookies(HttpResponseMessage response) => response.Headers.TryGetValues("Set-Cookie", out var all) ? all : [];

    /// <summary>像浏览器一样登录：去 Microsoft，带着 token 回来。</summary>
    private async Task<HttpResponseMessage> SignInAsync(Func<string, string> token, bool withCookies = true, McpServerFixture? server = null)
    {
        var http = Client(server ?? Server);
        var start = await http.GetAsync(OwnerSignIn.SignInPath);
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var query = QueryHelpers.ParseQuery(start.Headers.Location!.Query);
        Assert.Equal(("https://localhost/signin-oidc", "id_token", FakeMicrosoft.Client), (query["redirect_uri"].ToString(), query["response_type"].ToString(), query["client_id"].ToString()));

        var back = new HttpRequestMessage(HttpMethod.Post, "/signin-oidc")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["id_token"] = token(query["nonce"].ToString()), ["state"] = query["state"].ToString() })
        };
        back.Headers.Add("Origin", "https://login.microsoftonline.com");
        if (withCookies) back.Headers.Add("Cookie", string.Join("; ", Cookies(start).Select(c => c.Split(';')[0])));
        return await http.SendAsync(back);
    }

    private async Task<Browser> OwnerAsync(HttpResponseMessage? signedIn = null, McpServerFixture? server = null)
    {
        signedIn ??= await SignInAsync(nonce => _microsoft.Token(nonce));
        var cookie = Cookies(signedIn).Single(c => c.StartsWith(OwnerSignIn.CookieName)).Split(';')[0];
        return new(cookie, (string)(await JsonAsync(await SendAsync(HttpMethod.Get, "/api/visitor", cookie, null, null, server: server)))["csrfToken"]!);
    }

    /// <summary>agent 替 Albert 提一条建议。</summary>
    private async Task<string> ProposeAsync(string field = "body", string newValue = NewBody) =>
        (await Real.ProposeAsync(Page, field, "en-CA", newValue, "The soup has 382 mg of sodium per serving.", [Citations.SodiumLow.Quote], CancellationToken.None)).Id.ToString();
}
