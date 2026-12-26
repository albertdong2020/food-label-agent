using System.Globalization;
using System.Text.RegularExpressions;

namespace FoodLabel.McpServer.Notices;

/// <summary>在通知里找原话、数字和单位。只比较文字，不猜意思。</summary>
public sealed partial class NoticeText(string text)
{
    private static readonly (NoticeNutrient Nutrient, Regex Words)[] Nutrients =
    [
        (NoticeNutrient.SaturatedFat, new(@"(?i)\bsatur(ated|ates|és?)\b")), (NoticeNutrient.TransFat, new(@"(?i)\btrans\b")),
        (NoticeNutrient.Sugars, new(@"(?i)\b(sugars?|sucres?)\b")), (NoticeNutrient.Sodium, new(@"(?i)\bsodium\b")), (NoticeNutrient.Calcium, new(@"(?i)\bcalcium\b"))
    ];

    public string Text { get; } = Plain(text);

    /// <summary>一行一段，段里再按句号切。数字里的小数点后面没有空格，不会被切开。</summary>
    public IReadOnlyList<string> Sentences { get; } = text.Split('\n').SelectMany(l => SentenceEnd().Split(Plain(l))).Where(s => s != "").ToList();

    /// <summary>两种撇号、œ 的两种写法和多出来的空格，当作相同。</summary>
    public static string Plain(string text) =>
        Spaces().Replace(text.Replace('’', '\'').Replace("œ", "oe").Replace("Œ", "Oe"), " ").Trim();

    public bool Has(string quote) => Plain(quote) is { Length: > 0 } q && Text.Contains(q, StringComparison.Ordinal);

    /// <summary>有没有这几个完整的词，不管大小写。</summary>
    public static bool HasWords(string text, string words) => Regex.IsMatch(Plain(text), $@"(?i)(?<!\w){Regex.Escape(Plain(words))}(?!\w)");

    /// <summary>原话所在的句子。模型可能只抄了半句。</summary>
    public string Around(string quote)
    {
        var q = Plain(quote);
        return string.Join(" ", Sentences.Where(s => s.Contains(q, StringComparison.Ordinal) || q.Contains(s, StringComparison.Ordinal)).DefaultIfEmpty(q));
    }

    public static bool SaysPer100(string text) => Per100().IsMatch(text);

    public static bool SaysServing(string text) => Serving().IsMatch(text);

    /// <summary>"4,5" 和 "4.5" 相同。像 "1,200" 或 "1 200" 这种可能是一千二的，看不准，返回 null。</summary>
    public static decimal? Number(string text) =>
        PlainNumber().Match(text.Trim()) is { Success: true } m ? decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : null;

    /// <summary>这句话里带单位（g、mg）的数字，各自说的是哪种营养素。份量和 "per 100 g" 不算。</summary>
    public static IEnumerable<(decimal Value, NoticeNutrient Nutrient)> Amounts(string sentence)
    {
        foreach (Match m in Amount().Matches(WithoutServings(sentence)))
            if (Number(m.Groups[1].Value) is { } value && About(WithoutServings(sentence), m.Index) is { } nutrient) yield return (value, nutrient);
    }

    /// <summary>数字在原话里、说的是这种营养素、单位也对，就返回 null，否则返回原因。</summary>
    public static string? FindProblem(string quote, decimal value, NoticeNutrient nutrient)
    {
        var text = WithoutServings(Plain(quote));
        var found = Numbers().Matches(text).Where(m => Number(m.Value) == value).ToList();
        if (found.Count == 0) return "The number is not in the quoted words.";
        if (!found.Any(m => About(text, m.Index) == nutrient)) return "The quoted words do not clearly connect this number to this nutrient.";
        var unit = nutrient is NoticeNutrient.Sodium or NoticeNutrient.Calcium ? "mg" : "g";
        return found.Any(m => About(text, m.Index) == nutrient && UnitAfter(text[(m.Index + m.Length)..]) == unit) ? null : $"The unit is not clearly {unit}.";
    }

    /// <summary>通知里写的份量，例如 "30 g serving" 或 "the serving size goes from 115 g to 150 g"。</summary>
    public IEnumerable<(decimal Value, string Unit, string Sentence)> ServingSizes()
    {
        foreach (var s in Sentences)
        {
            var matches = ServingSize().IsMatch(s) ? SizeAmount().Matches(s) : ServingAmount().Matches(s);
            foreach (Match m in matches)
                if (Number(m.Groups["n"].Value) is { } n) yield return (n, m.Groups["u"].Value, s);
        }
    }

    /// <summary>离数字最近的、写在前面的营养素；前面没有就看后面第一个。</summary>
    private static NoticeNutrient? About(string text, int index)
    {
        var words = Nutrients.SelectMany(n => n.Words.Matches(text).Select(m => (n.Nutrient, m.Index))).OrderBy(w => w.Index).ToList();
        var before = words.Where(w => w.Index < index).ToList();
        return before.Count > 0 ? before[^1].Nutrient : words.Count > 0 ? words[0].Nutrient : null;
    }

    private static string? UnitAfter(string text) => Unit().Match(text) is not { Success: true } m ? null
        : m.Value.ToLowerInvariant() switch
        {
            "mg" => "mg",
            var u when u.StartsWith("milligram") => "mg",
            "g" => "g",
            var u when u.StartsWith("gram") => "g",
            _ => "other"
        };

    /// <summary>去掉 "per serving"、"per 250 mL serving" 这类只说明按什么算的话。</summary>
    public static string WithoutBasis(string text) => PerServing().Replace(WithoutServings(text), " ");

    private static string WithoutServings(string text) => ServingAmount().Replace(Per100().Replace(text, " "), " ");

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?<=[.!?])\s+")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"(?i)\b(per|par|pour|for each|in|dans)\s+100\s*(g|ml|grams?|grammes?)\b|/\s*100\s*(g|ml)\b")] private static partial Regex Per100();
    [GeneratedRegex(@"(?i)\b(per|par)\s+(serving|portion)\b")] private static partial Regex PerServing();
    [GeneratedRegex(@"(?i)\b(servings?|portions?)\b")] private static partial Regex Serving();
    [GeneratedRegex(@"(?i)^(\d+(?:[.,]\d{1,2})?)\s*(?:mg|g)?$")] private static partial Regex PlainNumber();
    [GeneratedRegex(@"(?<![\d.,])(?<!\d )\d+(?:[.,]\d+)?(?! ?\d)")] private static partial Regex Numbers();
    [GeneratedRegex(@"(?i)(?<![\d.,])(\d+(?:[.,]\d+)?)\s*(?:mg|g)\b")] private static partial Regex Amount();
    [GeneratedRegex(@"(?i)(?<!\w)(mg|mcg|µg|kg|g|milligram(me)?s?|gram(me)?s?)(?!\w)|%")] private static partial Regex Unit();
    [GeneratedRegex(@"(?i)(?<n>\d+(?:[.,]\d+)?)\s*(?<u>g|ml)[\s-]+(?:servings?|portions?)\b|\b(?:servings?|portions?)\s+(?:sizes?\s+)?(?:of|de)\s+(?<n>\d+(?:[.,]\d+)?)\s*(?<u>g|ml)\b")]
    private static partial Regex ServingAmount();
    [GeneratedRegex(@"(?i)\bserving size|\b(taille|grosseur|format) (de |d'une )(la )?portion|\bportion indiquée")] private static partial Regex ServingSize();
    [GeneratedRegex(@"(?i)(?<n>\d+(?:[.,]\d+)?)\s*(?<u>g|ml)\b")] private static partial Regex SizeAmount();
}
