using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FoodLabel.Retrieval;

/// <summary>把文字拆成词，给关键词检索用。</summary>
public static partial class Tokenizer
{
    // 小数（0.5、0,5）是一个词；百分号单独成词，因为 "15%" 和 "15 mL" 意思不同。
    [GeneratedRegex(@"\d+(?:[.,]\d+)?|[\p{L}]+|%")]
    private static partial Regex Word();

    // "2 300 mg" 里的空格是千位分隔符（法语写法），英语写成 "2,300"。
    [GeneratedRegex(@"(?<=\b\d{1,3})[\s,](?=\d{3}\b)")]
    private static partial Regex ThousandsSeparator();

    public static IReadOnlyList<string> Tokenize(string text) =>
        Word().Matches(ThousandsSeparator().Replace(RemoveAccents(text.ToLowerInvariant()), ""))
            .Select(m => m.Value.Replace(',', '.')).ToList();

    private static string RemoveAccents(string text)
    {
        // FormD 把 "é" 拆成 "e" 加一个重音符号，再把符号去掉。"œ" 不会被拆开，单独处理。
        var result = new StringBuilder(text.Length);
        foreach (var c in text.Replace("œ", "oe").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) result.Append(c);
        return result.ToString().Normalize(NormalizationForm.FormC);
    }
}
