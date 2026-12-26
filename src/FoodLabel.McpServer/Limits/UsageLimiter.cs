using System.Net;

namespace FoodLabel.McpServer.Limits;

/// <summary>Finish：人都处理完了，没有要重写的，agent 只做收尾，不用模型。</summary>
public enum WorkKind { ReadNotice, Run, Continue, Finish }

/// <summary>一次工作的上限。次数和 token 会交给 Python 执行，时间由 .NET 和 Python 都检查。</summary>
public sealed record WorkLimit(int MaxCalls, int MaxTokens, TimeSpan MaxTime)
{
    /// <summary>开始前预扣多少：上限加两成。三个分支同时跑，每次调用前才检查，所以可能稍微超出上限。</summary>
    public int Reserved => MaxTokens * 12 / 10;

    /// <summary>见 docs/07-demo-and-deploy-design.md 第 6 节。</summary>
    public static WorkLimit For(WorkKind kind) => kind switch
    {
        WorkKind.Run => new(20, 30_000, TimeSpan.FromSeconds(180)),
        WorkKind.Continue => new(10, 10_000, TimeSpan.FromSeconds(120)),
        WorkKind.Finish => new(0, 0, TimeSpan.FromSeconds(60)),
        WorkKind.ReadNotice => new(1, 3_000, TimeSpan.FromSeconds(60)), // 见 docs/decisions.md 第 59 条
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

/// <param name="Work">null 表示不能开始。用完一定要 Dispose。</param>
/// <param name="Problem">不能开始的原因，给访客看。</param>
/// <param name="RetryAfter">多久以后再试；不知道就是 null。</param>
public sealed record StartResult(Work? Work, string? Problem = null, TimeSpan? RetryAfter = null);

/// <summary>正在进行的一次工作，占一个位置。没有调用 Finish 就结束（出错、断线），预扣的 token 不退。</summary>
public sealed class Work(WorkLimit limit, Action<long> settle, Action release) : IDisposable
{
    private int _finished, _released;

    public WorkLimit Limit { get; } = limit;

    /// <summary>按实际用量结算，只算第一次。</summary>
    public void Finish(long tokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        if (Interlocked.Exchange(ref _finished, 1) == 0) settle(tokens);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) release();
    }
}

/// <summary>开始任何会花 token 的工作之前，都要先问这里。</summary>
public sealed class UsageLimiter(DailyTokens tokens, TimeProvider time)
{
    public const int MaxRunning = 2;
    public const int MaxRuns = 3;
    public const int MaxNotices = 5;
    public const int MaxNewVisitors = 10;

    /// <summary>当天剩下的不到这么多，就不开始新的，留给正在等批准的人重写用。</summary>
    public const int KeepForWaiting = 60_000;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly AddressLimit _runs = new(MaxRuns, Window, time);
    private readonly AddressLimit _notices = new(MaxNotices, Window, time);
    private readonly AddressLimit _visitors = new(MaxNewVisitors, Window, time);
    private int _running;

    /// <summary>建立访客不花 token，但位置有限，所以也按 IP 限次。</summary>
    public TimeSpan? TryAddVisitor(IPAddress? address) => _visitors.TryUse(address);

    public StartResult TryStart(WorkKind kind, IPAddress? address)
    {
        // 继续一次已经开始的运行，不按 IP 限次，否则访客会卡在一半。
        var limit = kind switch { WorkKind.Run => _runs, WorkKind.ReadNotice => _notices, _ => null };
        StartResult? result = null;
        bool Start() => (result = TryStart(kind)).Work is not null;

        if (limit is null) Start();
        else if (limit.TryUse(address, Start) is { } wait)
            return new(null, $"You have reached the limit for now. Please try again in {Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes))} min.", wait);
        return result!;
    }

    private StartResult TryStart(WorkKind kind)
    {
        // 读通知只要几秒，不占运行的位置。
        var takesSlot = kind != WorkKind.ReadNotice;
        if (takesSlot && Interlocked.Increment(ref _running) > MaxRunning)
        {
            Interlocked.Decrement(ref _running);
            return new(null, "Other visitors are running the agent right now. Please try again in a minute.", TimeSpan.FromMinutes(1));
        }

        var limit = WorkLimit.For(kind);
        void Release()
        {
            if (takesSlot) Interlocked.Decrement(ref _running);
        }
        if (limit.Reserved == 0) return new(new Work(limit, _ => { }, Release)); // 不花 token，额度用完也能做

        var started = false;
        try
        {
            if (tokens.TryTake(limit.Reserved, kind == WorkKind.Continue ? 0 : KeepForWaiting) is not { } day)
                return new(null, kind == WorkKind.Continue
                    ? "Today's budget for the demo is used up, so the agent cannot rewrite this draft. You can still approve or reject."
                    : "Today's budget for the demo is used up. You can still look at the recorded example. The budget resets at midnight UTC.",
                    UntilMidnight());
            started = true;
            return new(new Work(limit, actual => tokens.Settle(day, limit.Reserved, actual), Release));
        }
        finally
        {
            if (!started) Release();
        }
    }

    private TimeSpan UntilMidnight()
    {
        var now = time.GetUtcNow().UtcDateTime;
        return now.Date.AddDays(1) - now;
    }
}
