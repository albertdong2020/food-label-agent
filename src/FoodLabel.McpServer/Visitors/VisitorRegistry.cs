using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace FoodLabel.McpServer.Visitors;

/// <param name="Id">编号，在 cookie 里。只知道编号不能批准任何东西。agent 用的是运行的编号，见 RunService。</param>
/// <param name="CredentialHash">批准凭证的 hash。凭证本身只在访客浏览器的 cookie 里，server 不留原文，也从不交给 agent。</param>
/// <param name="CsrfToken">防伪 token。别的网站能让浏览器发请求，但读不到它。</param>
/// <param name="IsOwner">true：Albert 登录了，Workspace 会写真正的 Contentful。</param>
public sealed record Visitor(Guid Id, byte[] CredentialHash, string CsrfToken, DateTimeOffset ExpiresAt, Workspace Workspace, bool IsOwner = false);

/// <summary>现在有哪些访客。只放在内存里，2 小时后删除；server 重启就没有了。</summary>
public sealed class VisitorRegistry(Func<Workspace> newWorkspace, TimeProvider time, bool isOwner = false)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);
    public const int MaxVisitors = 500;

    private readonly ConcurrentDictionary<Guid, Visitor> _all = new();
    private readonly Lock _lock = new();

    public int Count => _all.Count;

    /// <summary>返回新的访客和要放进 cookie 的文字；人数满了返回 null。</summary>
    public (Visitor Visitor, string Cookie)? Create()
    {
        lock (_lock) // 数人数和加人要一起做，否则会超过上限
        {
            RemoveExpired();
            if (_all.Count >= MaxVisitors) return null;

            var secret = RandomText();
            var visitor = new Visitor(Guid.NewGuid(), Hash(secret), RandomText(), time.GetUtcNow() + Lifetime, newWorkspace(), isOwner);
            _all[visitor.Id] = visitor;
            return (visitor, $"{visitor.Id:N}.{secret}");
        }
    }

    /// <summary>只用编号找，不核对凭证，所以不能用来批准。</summary>
    public Visitor? Find(Guid id) => _all.TryGetValue(id, out var visitor) && visitor.ExpiresAt > time.GetUtcNow() ? visitor : null;

    /// <summary>核对 cookie 里的编号和凭证，两样都对才返回。</summary>
    public Visitor? Authenticate(string? cookie)
    {
        if (cookie?.Split('.') is not [var id, var secret] || !Guid.TryParseExact(id, "N", out var guid) || Find(guid) is not { } visitor) return null;
        return CryptographicOperations.FixedTimeEquals(Hash(secret), visitor.CredentialHash) ? visitor : null;
    }

    public void Remove(Guid id) => _all.TryRemove(id, out _);

    public void RemoveExpired()
    {
        var now = time.GetUtcNow();
        foreach (var visitor in _all.Values.Where(v => v.ExpiresAt <= now)) _all.TryRemove(visitor.Id, out _);
    }

    private static string RandomText() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}

/// <summary>没有人访问时也按时删除，不等下一位访客来。</summary>
public sealed class VisitorCleanup(VisitorRegistry visitors) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken)) visitors.RemoveExpired();
    }
}
