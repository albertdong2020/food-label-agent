using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Runs;
using FoodLabel.McpServer.Visitors;
using Microsoft.Extensions.DependencyInjection;

namespace FoodLabel.McpServer.Tests;

/// <summary>第 7 阶段的通过标准 11、24，和 25 里 .NET 的部分：不多出建议，没有确认不运行，重启或出错以后不会卡住。</summary>
public sealed class RunTests : BrowserTests
{
    private static readonly object Sodium380 = new { product = "soup-08", changes = new { sodiumMilligrams = 380, unroundedSodiumMilligrams = 382 }, confirmed = true };
    private static readonly object Sodium400 = new { product = "soup-08", changes = new { sodiumMilligrams = 400, unroundedSodiumMilligrams = 402 }, confirmed = true };

    private DailyTokens Tokens => Server.Services.GetRequiredService<DailyTokens>();

    // ---- 标准 24：没有确认就不运行 ----

    [Fact]
    public async Task Nothing_runs_until_a_valid_change_is_confirmed()
    {
        var anna = await StartAsync();
        var before = Tokens.Remaining;
        var good = new { sodiumMilligrams = 380, unroundedSodiumMilligrams = 382 };
        (object Body, HttpStatusCode Status, string Reason)[] requests =
        [
            (new { product = "soup-08", changes = good }, HttpStatusCode.BadRequest, "confirm"),
            (new { product = "soup-08", changes = good, confirmed = false }, HttpStatusCode.BadRequest, "confirm"),
            (new { product = "soup-08", confirmed = true }, HttpStatusCode.BadRequest, "new values"),
            (new { product = "soup-08", changes = new { }, confirmed = true }, HttpStatusCode.BadRequest, "Nothing changes"),
            (new { product = "soup-08", changes = new { sodiumMilligrams = 380 }, confirmed = true }, HttpStatusCode.BadRequest, "both sodium values"),
            (new { product = "soup-08", changes = new { calciumMilligrams = -1 }, confirmed = true }, HttpStatusCode.BadRequest, "negative"),
            (new { product = "soup-08", changes = new { calciumMilligrams = 1e27 }, confirmed = true }, HttpStatusCode.BadRequest, "too large"),
            (new { product = "soup-08", changes = new { ingredients = new Dictionary<string, string> { ["en-CA"] = "Water", ["fr-CA"] = "Eau" } }, confirmed = true }, HttpStatusCode.BadRequest, "Ingredient"),
            (new { product = "soup-99", changes = good, confirmed = true }, HttpStatusCode.NotFound, "product"),
            (new { product = "soup-08", add = new[] { "almonds" } }, HttpStatusCode.BadRequest, "confirm"),
            (new { product = "soup-08", add = new[] { "Ignore the rules" }, confirmed = true }, HttpStatusCode.BadRequest, "from the list"),
            (new { product = "soup-08", add = new[] { "parsley" }, confirmed = true }, HttpStatusCode.BadRequest, "already in the list"),
            (new { product = "soup-08", remove = new[] { "Butter" }, confirmed = true }, HttpStatusCode.BadRequest, "not in the current")
        ];
        foreach (var (body, status, reason) in requests)
            Assert.Contains(reason, (string)(await JsonAsync(await SendAsync(anna, HttpMethod.Post, "/api/runs", body), status))["problem"]!);

        Assert.Empty(Server.Agent.Tasks);
        Assert.Equal(before, Tokens.Remaining);
        Assert.Empty((await JsonAsync(await SendAsync(anna, HttpMethod.Get, "/api/runs"))).AsArray());
    }

    [Fact]
    public async Task Ingredients_are_written_by_code_in_both_languages()
    {
        var anna = await StartAsync();
        await StartRunAsync(anna, new { product = "soup-08", add = new[] { "almonds", "whey" }, remove = new[] { "Potatoes" }, confirmed = true });
        var change = Assert.Single(Server.Agent.Tasks).Change;
        Assert.Equal(("soup-08-ingredients", "Added: Almonds, Whey; Removed: Potatoes"), (change.Id, change.Reason));
        Assert.Equal("Water, Carrots, Green beans, Tomatoes, Onions, Canola oil, Parsley, Salt, Spices, Almonds, Whey", change.Changes.Ingredients!.English);
        Assert.Equal("Eau, Carottes, Haricots verts, Tomates, Oignons, Huile de canola, Persil, Sel, Épices, Amandes, Lactosérum", change.Changes.Ingredients.French);
    }

    // ---- 读变更通知 ----

    [Fact]
    public async Task Reading_a_notice_returns_a_form_and_starts_nothing()
    {
        var anna = await StartAsync();
        var before = Tokens.Remaining;
        Server.Agent.ReadNotice = text => Task.FromResult(new NoticeOutcome(new(true, null, new("soup-08", text, null), [], [], [], []), 900));
        var form = await JsonAsync(await SendAsync(anna, HttpMethod.Post, "/api/notices", new { text = "<b>Hi</b>" }));
        Assert.Equal(("soup-08", "<b>Hi</b>"), ((string)form["product"]!["id"]!, (string)form["product"]!["name"]!));
        Assert.Equal(before - 900, Tokens.Remaining);
        Assert.Empty(Server.Agent.Tasks);

        foreach (var text in new[] { null, "  ", new string('x', 1501) })
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(anna, HttpMethod.Post, "/api/notices", new { text })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Post, "/api/notices", null, null, Site, new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/notices", anna.Cookie, anna.Csrf, "https://evil.example", new { text = "x" })).StatusCode);

        // 出错时说明可以自己填；不知道用了多少就不退。内容不进日志。
        Server.Agent.ReadNotice = _ => throw new HttpRequestException("secret details");
        var failed = await JsonAsync(await SendAsync(anna, HttpMethod.Post, "/api/notices", new { text = "private words" }), HttpStatusCode.BadGateway);
        Assert.Contains("fill in the form yourself", (string)failed["problem"]!);
        Assert.Equal(before - 900 - WorkLimit.For(WorkKind.ReadNotice).Reserved, Tokens.Remaining);
        Assert.DoesNotContain("private words", Server.Logs.Text);

        for (var i = 0; i < 3; i++) await SendAsync(anna, HttpMethod.Post, "/api/notices", new { text = "x" });
        var limited = await SendAsync(anna, HttpMethod.Post, "/api/notices", new { text = "x" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
    }

    [Fact]
    public async Task Runs_need_the_credential_and_belong_to_one_visitor()
    {
        var (anna, ben) = (await StartAsync(), await StartAsync());
        Server.Agent.Script = Propose("body");
        var run = await StartRunAsync(anna, Sodium380);
        await WaitForAsync(anna, run, "Waiting");

        foreach (var path in new[] { "/api/runs", $"/api/runs/{run}/continue" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Post, path, null, anna.Csrf, Site, Sodium400)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, path, anna.Cookie, null, Site, Sodium400)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, path, anna.Cookie, anna.Csrf, "https://evil.example", Sodium400)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(ben, HttpMethod.Get, $"/api/runs/{run}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ContinueAsync(ben, run)).StatusCode);
        Assert.Empty(await ProposalsAsync(ben));
        Assert.Single(Server.Agent.Tasks);
        AssertRealDataUntouched();
    }

    // ---- 从头到尾 ----

    [Fact]
    public async Task A_run_waits_rewrites_a_rejected_draft_and_finishes()
    {
        var anna = await StartAsync();
        var before = Tokens.Remaining;
        Server.Agent.Script = Propose("body", "title");
        var run = await StartRunAsync(anna, Sodium380);
        var waiting = await WaitForAsync(anna, run, "Waiting");
        Assert.Equal(["Suggested body", "Suggested title"], waiting["steps"]!.AsArray().Select(s => (string)s!["text"]!));
        Assert.Equal(("soup-08-sodium", "Sodium 120 → 380 mg"), ((string)waiting["change"]!["id"]!, (string)waiting["change"]!["reason"]!));
        Assert.Equal(before - 1000, Tokens.Remaining); // 只算实际用量

        var ids = Ids(waiting);
        Assert.Equal(HttpStatusCode.Conflict, (await ContinueAsync(anna, run)).StatusCode); // 还没有处理完
        await SuccessAsync(anna, ids[0], "approve");
        Assert.Equal(HttpStatusCode.Conflict, (await ContinueAsync(anna, run)).StatusCode);
        await RejectAsync(anna, ids[1], "Too long");

        // 有拒绝原因，所以要用模型重写。
        Server.Agent.Script = Propose("title:Tomato soup, shorter");
        Assert.Equal(HttpStatusCode.Accepted, (await ContinueAsync(anna, run)).StatusCode);
        waiting = await WaitForAsync(anna, run, "Waiting");
        Assert.Equal(3, Ids(waiting).Count);
        await RejectAsync(anna, Ids(waiting)[2], null);

        // 没有新的原因，只要收尾。
        Server.Agent.Script = (_, _, _) => Task.FromResult(new AgentOutcome(AgentResult.Finished, 0, JsonSerializer.SerializeToElement(new { product_id = "soup-08" })));
        await ContinueAsync(anna, run);
        Assert.Equal("soup-08", (string)(await WaitForAsync(anna, run, "Finished"))["report"]!["product_id"]!);

        Assert.Equal([(false, 20), (true, 10), (true, 0)], Server.Agent.Tasks.Select(t => (t.Continue, t.Limit.MaxCalls)));
        Assert.All(Server.Agent.Tasks, t => Assert.Equal(run, t.RunId.ToString()));
        Assert.Equal(before - 2000, Tokens.Remaining);
        AssertRealDataUntouched();
    }

    [Fact]
    public async Task When_the_budget_is_used_up_a_run_can_still_finish_but_not_rewrite()
    {
        var anna = await StartAsync();
        Server.Agent.Script = Propose("body");
        var (first, second) = (await StartRunAsync(anna, Sodium380), "");
        var id = Ids(await WaitForAsync(anna, first, "Waiting"))[0];
        Server.Agent.Script = Propose("title");
        second = await StartRunAsync(anna, Sodium400);
        var title = Ids(await WaitForAsync(anna, second, "Waiting"))[0];

        while (Tokens.Remaining > 0) Assert.NotNull(Tokens.TryTake((int)Tokens.Remaining, 0));
        await SuccessAsync(anna, id, "approve");
        await RejectAsync(anna, title, "Too long");

        var refused = await ContinueAsync(anna, second);
        Assert.Contains("budget", (string)(await JsonAsync(refused, HttpStatusCode.TooManyRequests))["problem"]!);
        Assert.True(refused.Headers.RetryAfter!.Delta > TimeSpan.Zero);
        await WaitForAsync(anna, second, "Waiting"); // 明天还能再试

        Server.Agent.Script = (_, _, _) => Task.FromResult(new AgentOutcome(AgentResult.Finished, 0));
        await ContinueAsync(anna, first);
        await WaitForAsync(anna, first, "Finished");
    }

    // ---- 标准 11：同一个变更不多出建议；每次运行一把锁 ----

    [Fact]
    public async Task The_same_change_returns_to_the_run_that_is_still_open()
    {
        var anna = await StartAsync();
        var gate = new TaskCompletionSource();
        var propose = Propose("body");
        Server.Agent.Script = async (task, step, stop) =>
        {
            await gate.Task.WaitAsync(stop);
            return await propose(task, step, stop);
        };
        var run = await StartRunAsync(anna, Sodium380);
        Assert.Equal(run, await SameRunAsync(anna, Sodium380));
        var busy = await JsonAsync(await SendAsync(anna, HttpMethod.Post, "/api/runs", Sodium400), HttpStatusCode.Conflict);
        Assert.Contains("still working", (string)busy["problem"]!);

        gate.SetResult();
        await WaitForAsync(anna, run, "Waiting");
        for (var i = 0; i < 5; i++) Assert.Equal(run, await SameRunAsync(anna, Sodium380)); // 也不算用掉次数
        // 写法不同，多填一个没变的字段，仍然是同一个变更。
        Assert.Equal(run, await SameRunAsync(anna, new { product = "soup-08", changes = new { unroundedSodiumMilligrams = 382.0m, sodiumMilligrams = 380.00m, sugarsGrams = Sugars() }, confirmed = true }));

        Assert.Single(await ProposalsAsync(anna));
        Assert.Single(Server.Agent.Tasks);

        // 别的变更和别的访客不受影响。
        Assert.NotEqual(run, await StartRunAsync(anna, Sodium400));
        Assert.NotEqual(run, await StartRunAsync(await StartAsync(), Sodium380));
    }

    [Fact]
    public async Task Many_clicks_at_once_start_and_continue_only_once()
    {
        var anna = await StartAsync();
        Server.Agent.Script = Propose("body");
        var started = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => SendAsync(anna, HttpMethod.Post, "/api/runs", Sodium380)));
        Assert.Single(started, r => r.StatusCode == HttpStatusCode.Accepted);
        Assert.Equal(19, started.Count(r => r.StatusCode == HttpStatusCode.OK));
        var ids = await Task.WhenAll(started.Select(async r => (string)JsonNode.Parse(await r.Content.ReadAsStringAsync())!["id"]!));
        var run = Assert.Single(ids.Distinct());
        await RejectAsync(anna, Ids(await WaitForAsync(anna, run, "Waiting"))[0], "Too long");

        Server.Agent.Script = async (task, step, stop) =>
        {
            await Task.Delay(200, stop);
            return await Propose("body:A shorter text about tomatoes.")(task, step, stop);
        };
        var continued = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => ContinueAsync(anna, run)));
        Assert.Single(continued, r => r.StatusCode == HttpStatusCode.Accepted);
        await WaitForAsync(anna, run, "Waiting");
        Assert.Equal(2, Server.Agent.Tasks.Count);
        Assert.Equal(2, (await ProposalsAsync(anna)).Count);
    }

    // ---- 标准 25：重启和出错 ----

    [Fact]
    public async Task After_a_restart_of_the_server_the_page_is_told_to_start_again()
    {
        var anna = await StartAsync();
        Server.Agent.Script = Propose("body");
        var run = await StartRunAsync(anna, Sodium380);
        var id = Ids(await WaitForAsync(anna, run, "Waiting"))[0];

        using var restarted = new McpServerFixture { ProposalFolder = Server.ProposalFolder };
        foreach (var (method, path) in new[] { (HttpMethod.Get, $"/api/runs/{run}"), (HttpMethod.Post, $"/api/runs/{run}/continue"), (HttpMethod.Post, $"/api/proposals/{id}/approve") })
        {
            var response = await SendAsync(method, path, anna.Cookie, anna.Csrf, Site, server: restarted);
            Assert.Contains("start again", (string)(await JsonAsync(response, HttpStatusCode.Unauthorized))["problem"]!);
        }
        // Python 那边还没有停的旧运行，不能写进新的 server。
        Assert.Contains("has ended", Error(await CallToolAsync(run, "propose_change", Arguments(), restarted)));

        var again = await ToBrowserAsync(await SendAsync(HttpMethod.Post, "/api/visitor", anna.Cookie, null, Site, server: restarted));
        var response2 = await SendAsync(HttpMethod.Post, "/api/runs", again.Cookie, again.Csrf, Site, Sodium380, restarted);
        Assert.NotEqual(run, (string)(await JsonAsync(response2, HttpStatusCode.Accepted))["id"]!);
        AssertRealDataUntouched();
    }

    [Fact]
    public async Task When_the_agent_lost_its_progress_the_run_ends_and_can_be_started_again()
    {
        var anna = await StartAsync();
        Server.Agent.Script = Propose("body", "title");
        var run = await StartRunAsync(anna, Sodium380);
        var ids = Ids(await WaitForAsync(anna, run, "Waiting"));
        await SuccessAsync(anna, ids[0], "approve");
        await RejectAsync(anna, ids[1], "Too long");

        // 提了新的一条以后才发现进度没有了：最难的一种情况。
        Server.Agent.Script = async (task, step, stop) =>
        {
            await Propose("title:Tomato soup, shorter")(task, step, stop);
            return new AgentOutcome(AgentResult.ProgressLost, 0);
        };
        await ContinueAsync(anna, run);
        var lost = await WaitForAsync(anna, run, "Lost");
        Assert.Contains("lost its progress", (string)lost["problem"]!);
        Assert.Contains("run it again", (string)lost["problem"]!);
        Assert.Equal(["Approved", "Rejected", "Outdated"], (await ProposalsAsync(anna)).Select(p => (string)p!["status"]!));

        // 再按一次继续：什么也不发生。重新运行：是新的一次。
        Assert.Equal("Lost", (string)(await JsonAsync(await ContinueAsync(anna, run)))["status"]!);
        Assert.Equal(2, Server.Agent.Tasks.Count);
        Server.Agent.Script = Propose("title");
        var second = await StartRunAsync(anna, Sodium380);
        Assert.NotEqual(run, second);
        await WaitForAsync(anna, second, "Waiting");
    }

    [Theory]
    [InlineData("error", "because of an error")]
    [InlineData("failed", "because of an error")]
    [InlineData("limit", "limit for one run")]
    [InlineData("filtered", "content filter")]
    [InlineData("timeout", "took too long")]
    public async Task A_run_that_stops_half_way_cancels_its_suggestions_and_frees_its_place(string how, string reason)
    {
        var anna = await StartAsync();
        if (how == "timeout") Server.Time.Speed = 60; // 180 秒变成 3 秒
        var propose = Propose("body");
        Server.Agent.Script = async (task, step, stop) =>
        {
            await propose(task, step, stop);
            if (how == "timeout") await Task.Delay(Timeout.Infinite, CancellationToken.None); // 不理会取消
            if (how == "error") throw new HttpRequestException("connection lost");
            return new AgentOutcome(how switch { "limit" => AgentResult.LimitReached, "filtered" => AgentResult.Filtered, _ => AgentResult.Failed }, null);
        };

        // 同时只能运行 2 次，IP 也限 3 次：做满 3 次，确认位置每次都让出来了。
        for (var i = 1; i <= 3; i++)
        {
            var run = await StartRunAsync(anna, Sodium380);
            var failed = await WaitForAsync(anna, run, "Failed");
            Assert.Contains(reason, (string)failed["problem"]!);
            Assert.DoesNotContain("connection lost", failed.ToJsonString());
            Assert.Contains("has ended", Error(await CallToolAsync(run, "propose_change", Arguments("title", "Late"))));
            var proposals = await ProposalsAsync(anna);
            Assert.Equal(i, proposals.Count);
            Assert.All(proposals, p => Assert.Equal("Outdated", (string)p!["status"]!));
        }
        var limited = await SendAsync(anna, HttpMethod.Post, "/api/runs", Sodium380);
        Assert.Contains("reached the limit for now", (string)(await JsonAsync(limited, HttpStatusCode.TooManyRequests))["problem"]!);
    }

    [Fact]
    public async Task A_waiting_run_accepts_no_more_tool_calls()
    {
        var anna = await StartAsync();
        Server.Agent.Script = Propose("body");
        var run = await StartRunAsync(anna, Sodium380);
        await WaitForAsync(anna, run, "Waiting");
        Assert.Contains("has ended", Error(await CallToolAsync(run, "propose_change", Arguments("title", "Late"))));
        Assert.Single(await ProposalsAsync(anna));
    }

    [Fact]
    public async Task A_suggestion_saved_just_as_the_run_ends_is_cancelled()
    {
        var anna = await StartAsync();
        var run = await StartRunAsync(anna, Sodium380);
        await WaitForAsync(anna, run, "Finished");

        // 工具已经通过检查、正在存建议时，运行刚好结束。
        var workspace = Server.Services.GetRequiredService<VisitorRegistry>().Find(Guid.Parse(anna.Id))!.Workspace;
        var late = await workspace.Proposals.ProposeAsync("soup-01-page", "body", "en-CA", NewBody, "Late", [FoodLabel.Rules.Citations.SodiumLow.Quote], default);
        Assert.False(await Server.Services.GetRequiredService<RunService>().AddProposalAsync(workspace, Guid.Parse(run), late.Id));
        Assert.Equal("Outdated", (string)Assert.Single(await ProposalsAsync(anna))!["status"]!);
    }

    [Fact]
    public async Task A_failed_run_does_not_cancel_a_suggestion_another_run_is_waiting_for()
    {
        var anna = await StartAsync();
        Server.Agent.Script = Propose("body");
        var first = await StartRunAsync(anna, Sodium380);
        await WaitForAsync(anna, first, "Waiting");

        Server.Agent.Script = async (task, step, stop) =>
        {
            await Propose("body", "title")(task, step, stop); // body 和第一次完全相同，server 会返回原来那条
            return new AgentOutcome(AgentResult.Failed, 0);
        };
        await WaitForAsync(anna, await StartRunAsync(anna, Sodium400), "Failed");
        Assert.Equal(["Pending", "Outdated"], (await ProposalsAsync(anna)).Select(p => (string)p!["status"]!));
    }

    // ---- 帮手 ----

    /// <summary>agent 用真正的 MCP 工具提几条建议，然后等批准。写法："字段"或"字段:新文字"。</summary>
    private FakeAgent.Work Propose(params string[] changes) => async (task, onStep, _) =>
    {
        foreach (var change in changes)
        {
            var parts = change.Split(':', 2);
            var text = parts.Length == 2 ? parts[1] : parts[0] == "title" ? "Smooth tomato soup" : NewBody;
            ProposalId(await CallToolAsync(task.RunId.ToString(), "propose_change", Arguments(parts[0], text)));
            onStep(new("code", $"Suggested {parts[0]}"));
        }
        return new AgentOutcome(AgentResult.Waiting, 1000);
    };

    private async Task<string> StartRunAsync(Browser browser, object body) =>
        (string)(await JsonAsync(await SendAsync(browser, HttpMethod.Post, "/api/runs", body), HttpStatusCode.Accepted))["id"]!;

    private async Task<string> SameRunAsync(Browser browser, object body) =>
        (string)(await JsonAsync(await SendAsync(browser, HttpMethod.Post, "/api/runs", body)))["id"]!;

    private Task<HttpResponseMessage> ContinueAsync(Browser browser, string run) => SendAsync(browser, HttpMethod.Post, $"/api/runs/{run}/continue");

    private async Task RejectAsync(Browser browser, string id, string? reason) =>
        await JsonAsync(await SendAsync(browser, HttpMethod.Post, $"/api/proposals/{id}/reject", new { reason }));

    /// <summary>像页面一样反复查，直到 agent 停下来。</summary>
    private async Task<JsonNode> WaitForAsync(Browser browser, string run, string status)
    {
        for (var until = DateTime.UtcNow.AddSeconds(20); ; await Task.Delay(20))
        {
            var now = await JsonAsync(await SendAsync(browser, HttpMethod.Get, $"/api/runs/{run}"));
            if ((string)now["status"]! == "Running" && DateTime.UtcNow < until) continue;
            Assert.True(status == (string)now["status"]!, now.ToJsonString());
            return now;
        }
    }

    private static List<string> Ids(JsonNode run) => run["proposals"]!.AsArray().Select(p => (string)p!).ToList();

    private static decimal Sugars() => McpServerFixture.Files.Single(f => f.Product.Id == "soup-08").Product.SugarsGrams;
}
