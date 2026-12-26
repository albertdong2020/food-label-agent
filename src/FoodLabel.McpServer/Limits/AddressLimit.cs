using System.Net;
using System.Net.Sockets;

namespace FoodLabel.McpServer.Limits;

/// <summary>同一个 IP 在一段时间里最多几次。只放在内存里，过了时间就删除。</summary>
public sealed class AddressLimit(int max, TimeSpan window, TimeProvider time)
{
    private readonly Dictionary<string, Queue<DateTimeOffset>> _used = [];
    private readonly Lock _lock = new();

    /// <summary>可以就记一次，返回 null；不可以就返回还要等多久。</summary>
    /// <param name="alsoNeeded">其他条件，返回 false 就不算这一次。</param>
    public TimeSpan? TryUse(IPAddress? address, Func<bool>? alsoNeeded = null)
    {
        var (key, now) = (Key(address), time.GetUtcNow());
        lock (_lock)
        {
            foreach (var (k, times) in _used.ToList())
            {
                while (times.TryPeek(out var first) && first <= now - window) times.Dequeue();
                if (times.Count == 0) _used.Remove(k);
            }

            if (_used.TryGetValue(key, out var mine) && mine.Count >= max) return mine.Peek() + window - now;
            if (alsoNeeded?.Invoke() == false) return null;
            if (mine is null) _used[key] = mine = new();
            mine.Enqueue(now);
            return null;
        }
    }

    /// <summary>IPv6 按前 64 位算：一个家庭或一台机器通常分到整段，换着用就能绕过限制。</summary>
    private static string Key(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8)) : address.ToString();
    }
}
