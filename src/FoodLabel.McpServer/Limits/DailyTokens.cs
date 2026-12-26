using System.Text.Json;

namespace FoodLabel.McpServer.Limits;

/// <summary>
/// 所有访客合计，当天用了多少 token。存在文件里，重启后还在。按 UTC 算一天。
/// 先扣后用：开始前按上限扣掉并存盘，结束后才退回没用完的，所以中途断了只会多算，不会少算。
/// </summary>
public sealed class DailyTokens(string folder, int limit, TimeProvider time, ILogger<DailyTokens> logger)
{
    private sealed record Usage(DateOnly Day, long Tokens);

    private readonly Lock _lock = new();
    private readonly string _path = Path.Combine(folder, "tokens.json");
    private Usage? _usage;

    public long Remaining
    {
        get { lock (_lock) return Math.Max(0, limit - Today().Tokens); }
    }

    /// <summary>扣掉 tokens。剩下的不到 needed 就不扣，返回 null。</summary>
    /// <returns>算在哪一天。退回时要用。</returns>
    public DateOnly? TryTake(int tokens, int needed)
    {
        lock (_lock)
        {
            var today = Today();
            if (limit - today.Tokens < Math.Max(tokens, needed)) return null;
            Save(today with { Tokens = today.Tokens + tokens }); // 存不了盘会报错，这次就不能开始
            return today.Day;
        }
    }

    /// <summary>按实际用量结算。过了半夜，昨天没用完的不退到今天；超出的照样算进今天。</summary>
    public void Settle(DateOnly day, int taken, long actual)
    {
        lock (_lock)
        {
            var today = Today();
            var change = actual - taken;
            if (change == 0 || (change < 0 && today.Day != day)) return;
            Save(today with { Tokens = Math.Max(0, today.Tokens + change) });
        }
    }

    private Usage Today()
    {
        var day = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        _usage ??= Load(day);
        return _usage.Day == day ? _usage : _usage = new Usage(day, 0);
    }

    private Usage Load(DateOnly day)
    {
        if (!File.Exists(_path)) return new Usage(day, 0);
        try
        {
            return JsonSerializer.Deserialize<Usage>(File.ReadAllText(_path)) is { Tokens: >= 0 } saved
                ? saved : throw new JsonException("内容不对");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 不知道今天用了多少，就当作用完了，明天自动恢复。
            logger.LogError(ex, "读不了 {Path}，今天不再开始新的运行", _path);
            return new Usage(day, limit);
        }
    }

    private void Save(Usage usage)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(usage));
        File.Move(_path + ".tmp", _path, overwrite: true);
        _usage = usage;
    }
}
