using System.Text.RegularExpressions;

namespace FoodLabel.McpServer.Proposals;

/// <summary>草稿里不能有原文没有的网址。草稿允许新增几个词，一个短网址就能混进来，见 docs/decisions.md 第 67 条。</summary>
public static partial class Links
{
    /// <summary>返回一个新出现的网址；没有就是 null。</summary>
    public static string? FindNew(string oldText, string newText)
    {
        var known = Find(oldText).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Find(newText).FirstOrDefault(l => !known.Contains(l));
    }

    // 句子最后的标点不算网址的一部分。
    private static IEnumerable<string> Find(string text) => Pattern().Matches(text).Select(m => m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '"', '\'', '”', '»'));

    // 三种写法：有协议的（https://…、mailto:…）、www. 开头的、只写网域的（shop.example/win）。
    // 网域的最后一段要全是小写或全是大写，所以句号后漏了空格（"salt.Serve"）不算。
    [GeneratedRegex(@"(?i:\b[a-z][a-z0-9+.-]*://\S+|\b(?:mailto|javascript|data):\S+|\bwww\.\S+)|(?<![\w.])(?:[A-Za-z0-9-]+\.)+(?:[a-z]{2,}|[A-Z]{2,})\b(?:/\S*)?")]
    private static partial Regex Pattern();
}
