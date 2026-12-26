using System.Net;
using System.Net.Sockets;
using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Visitors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FoodLabel.McpServer.Tests;

/// <summary>第 7 阶段的通过标准 10 里 .NET 的部分：超过上限就停下，说明原因；重启后当天的用量还在。</summary>
public sealed class LimitTests : IDisposable
{
    private const int Daily = 200_000;
    private static readonly IPAddress Anna = IPAddress.Parse("203.0.113.1");

    private readonly string _folder = Directory.CreateTempSubdirectory("limits-").FullName;
    private readonly TestTime _time = new();

    // 从中午开始，测试不会碰巧跨过半夜。
    public LimitTests() => _time.Ahead = DateTime.UtcNow.Date.AddDays(1).AddHours(12) - DateTime.UtcNow;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private DailyTokens Tokens(int limit = Daily) => new(_folder, limit, _time, NullLogger<DailyTokens>.Instance);
    private UsageLimiter Limiter(int limit = Daily) => new(Tokens(limit), _time);
    private static IPAddress Address(int n) => IPAddress.Parse($"198.51.100.{n}");

    private static void Refused(StartResult result, string reason)
    {
        Assert.Null(result.Work);
        Assert.Contains(reason, result.Problem);
        Assert.True(result.RetryAfter > TimeSpan.Zero);
    }

    // ---- 次数 ----

    [Theory]
    [InlineData(WorkKind.Run, 3)]
    [InlineData(WorkKind.ReadNotice, 5)]
    public void Each_address_has_a_limit_per_ten_minutes(WorkKind kind, int max)
    {
        var limiter = Limiter();
        for (var i = 0; i < max; i++) Do(limiter, kind, Anna);
        Refused(limiter.TryStart(kind, Anna), "try again in 10 min");
        Refused(limiter.TryStart(kind, Anna.MapToIPv6()), "limit for now"); // 同一个 IP 的另一种写法
        Do(limiter, kind, Address(2));

        _time.Ahead += TimeSpan.FromMinutes(10);
        Do(limiter, kind, Anna);
    }

    [Fact]
    public void Changing_the_last_half_of_an_ipv6_address_does_not_help()
    {
        var limiter = Limiter();
        for (var i = 1; i <= 3; i++) Do(limiter, WorkKind.Run, IPAddress.Parse($"2001:db8:1:1::{i}"));
        Refused(limiter.TryStart(WorkKind.Run, IPAddress.Parse("2001:db8:1:1:ffff::9")), "limit for now");
        Do(limiter, WorkKind.Run, IPAddress.Parse("2001:db8:1:2::1"));
    }

    [Fact]
    public void Being_refused_for_another_reason_does_not_use_up_an_attempt()
    {
        var limiter = Limiter();
        using (Start(limiter, WorkKind.Run, Address(1)))
        using (Start(limiter, WorkKind.Run, Address(2)))
            for (var i = 0; i < 5; i++) Refused(limiter.TryStart(WorkKind.Run, Anna), "Other visitors");
        for (var i = 0; i < 3; i++) Do(limiter, WorkKind.Run, Anna);
    }

    [Fact]
    public void Continuing_is_not_limited_by_address()
    {
        var limiter = Limiter();
        for (var i = 0; i < 10; i++) Do(limiter, WorkKind.Continue, Anna);
    }

    // ---- 同时运行 ----

    [Fact]
    public void Two_at_a_time_and_a_place_is_freed_only_once()
    {
        var limiter = Limiter();
        var first = Start(limiter, WorkKind.Run, Address(1));
        using var second = Start(limiter, WorkKind.Continue, Address(2));
        Refused(limiter.TryStart(WorkKind.Run, Address(3)), "Other visitors");
        Refused(limiter.TryStart(WorkKind.Continue, Address(3)), "Other visitors");
        Do(limiter, WorkKind.ReadNotice, Address(3)); // 读通知不占位置

        first.Dispose();
        first.Dispose();
        using var third = Start(limiter, WorkKind.Run, Address(3));
        Refused(limiter.TryStart(WorkKind.Run, Address(4)), "Other visitors");
    }

    [Fact]
    public async Task Many_requests_at_once_cannot_pass_the_limits()
    {
        var limiter = Limiter();
        var results = await Task.WhenAll(Enumerable.Range(1, 100).Select(i => Task.Run(() => limiter.TryStart(WorkKind.Run, Address(i)))));
        Assert.Equal(2, results.Count(r => r.Work is not null));
        Assert.Equal(Daily - 72_000, Tokens().Remaining);
    }

    // ---- 每天的 token ----

    [Fact]
    public void Tokens_are_taken_first_and_the_rest_is_given_back()
    {
        var tokens = Tokens();
        var limiter = new UsageLimiter(tokens, _time);
        using var work = Start(limiter, WorkKind.Run, Anna);
        Assert.Equal((20, 30_000, 180.0), (work.Limit.MaxCalls, work.Limit.MaxTokens, work.Limit.MaxTime.TotalSeconds));
        Assert.Equal(Daily - 36_000, tokens.Remaining);

        work.Finish(6_100);
        work.Finish(0); // 第二次不算
        Assert.Equal(Daily - 6_100, tokens.Remaining);
    }

    [Fact]
    public void Nothing_is_given_back_after_a_crash_and_usage_survives_a_restart()
    {
        Start(Limiter(), WorkKind.Run, Anna).Dispose(); // 出错：没有结算
        Assert.Equal(Daily - 36_000, Tokens().Remaining); // 每次 Tokens() 都重新读文件，相当于重启

        Start(Limiter(), WorkKind.Continue, Anna); // 程序直接没了：连 Dispose 都没有
        Assert.Equal(Daily - 48_000, Tokens().Remaining);
    }

    [Fact]
    public void The_last_tokens_are_kept_for_people_who_are_waiting()
    {
        var limiter = Limiter(limit: 71_999);
        Do(limiter, WorkKind.Continue, Anna, used: 12_000); // 剩 59,999
        Refused(limiter.TryStart(WorkKind.Run, Anna), "budget for the demo is used up");
        Refused(limiter.TryStart(WorkKind.ReadNotice, Anna), "budget for the demo is used up");

        for (var i = 0; i < 4; i++) Do(limiter, WorkKind.Continue, Anna, used: 12_000); // 剩 11,999
        Refused(limiter.TryStart(WorkKind.Continue, Anna), "You can still approve or reject");
    }

    [Fact]
    public void A_new_day_starts_at_midnight_and_yesterdays_rest_is_not_added_to_it()
    {
        var tokens = Tokens();
        var limiter = new UsageLimiter(tokens, _time);
        using var late = Start(limiter, WorkKind.Run, Address(1));
        using var over = Start(limiter, WorkKind.Continue, Address(2));

        _time.Ahead += TimeSpan.FromHours(12);
        Assert.Equal(Daily, tokens.Remaining);
        late.Finish(1_000);
        Assert.Equal(Daily, tokens.Remaining);
        over.Finish(15_000); // 比预扣的 12,000 多，多的算进今天
        Assert.Equal(Daily - 3_000, tokens.Remaining);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("null")]
    [InlineData("""{"Day":"2026-12-26","Tokens":-5000000}""")]
    public void A_damaged_file_stops_new_work_until_the_next_day(string content)
    {
        File.WriteAllText(Path.Combine(_folder, "tokens.json"), content);
        var limiter = Limiter();
        Refused(limiter.TryStart(WorkKind.Run, Anna), "used up");
        _time.Ahead += TimeSpan.FromDays(1);
        Do(limiter, WorkKind.Run, Anna);
    }

    [Fact]
    public void Work_does_not_start_when_usage_cannot_be_saved()
    {
        var blocked = Path.Combine(_folder, "a-file");
        File.WriteAllText(blocked, "");
        var limiter = new UsageLimiter(new DailyTokens(blocked, Daily, _time, NullLogger<DailyTokens>.Instance), _time);
        // 位置也要还回来，否则第 3 次的原因会不同。
        for (var i = 0; i < 3; i++) Assert.ThrowsAny<IOException>(() => limiter.TryStart(WorkKind.Run, Anna));
    }

    // ---- 线上：真的打开端口 ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_public_site_counts_the_real_address_and_ignores_invented_ones(bool platformReadsAddress)
    {
        using var server = new McpServerFixture { PublicPorts = (FreePort(), FreePort()), PlatformReadsAddress = platformReadsAddress };
        server.UseKestrel();
        server.StartServer();
        using var http = new HttpClient(new HttpClientHandler { UseCookies = false });
        var site = $"http://localhost:{server.PublicPorts!.Value.Port}";

        async Task<HttpResponseMessage> StartVisitor(string forwardedFor)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{site}/api/visitor");
            request.Headers.Add("Origin", site);
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            return await http.SendAsync(request);
        }

        // 前面的是访客自己编的，最后一个才是 App Service 加的。
        for (var i = 0; i < UsageLimiter.MaxNewVisitors; i++)
            Assert.Equal(HttpStatusCode.OK, (await StartVisitor($"10.0.0.{i}, 203.0.113.1:{5000 + i}")).StatusCode);
        var refused = await StartVisitor("10.0.0.99, 203.0.113.1:6000");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 600);
        Assert.Contains("try again", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await StartVisitor("203.0.113.1, 203.0.113.2:5000")).StatusCode);
        Assert.Equal(UsageLimiter.MaxNewVisitors + 1, server.Services.GetRequiredService<VisitorRegistry>().Count);
    }

    // ---- 帮手 ----

    private static Work Start(UsageLimiter limiter, WorkKind kind, IPAddress address)
    {
        var result = limiter.TryStart(kind, address);
        Assert.True(result.Work is not null, result.Problem);
        return result.Work;
    }

    private static void Do(UsageLimiter limiter, WorkKind kind, IPAddress address, long used = 100)
    {
        using var work = Start(limiter, kind, address);
        work.Finish(used);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
