using System.Globalization;
using System.Text.RegularExpressions;

namespace FoodLabel.McpServer.Notices;

/// <summary>在通知里找原话、数字和单位。只比较文字，不猜意思。</summary>
public sealed partial class NoticeText(string text)
{
    private static readonly (NoticeNutrient Nutrient, Regex Words)[] Nutrients =
    [
        (NoticeNutrient.SaturatedFat, new(@"(?i)\b((acides |matières )?gras(ses)? |lipides )?satur(ated|ates|és?|ées)\b")), (NoticeNutrient.TransFat, new(@"(?i)\b((acides )?gras |lipides )?trans\b")),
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

    /// <summary>
    /// 这句话里带单位（g、mg）的数字，各自说的是哪种营养素。份量和 "per 100 g" 不算。
    /// 单位也可以写在表格的标题里（"Sodium (mg) | 580 | 500"），或者两个数字共用一个（"13 to 11 g"）。
    /// </summary>
    /// <returns>Difference：说的是差多少（"by 3 g"），不是新的数值。</returns>
    public static IEnumerable<(decimal Value, NoticeNutrient Nutrient, bool Difference)> Amounts(string sentence)
    {
        var text = WithoutServings(sentence);
        foreach (Match m in Numbers().Matches(text))
            if (Number(m.Value) is { } value && About(text, m) is { } nutrient && (OwnUnit().IsMatch(After(text, m)) || HeaderUnit(text, m) is not null))
                yield return (value, nutrient, IsDifference(text, m));
    }

    /// <summary>有没有写这种营养素变了百分之几，例如 "by 15 %"。</summary>
    public static bool HasPercentChange(string sentence, NoticeNutrient nutrient) =>
        Numbers().Matches(sentence).Any(m => Percent().IsMatch(After(sentence, m)) && About(sentence, m) == nutrient && IsDifference(sentence, m));

    /// <summary>数字在原话里、说的是这种营养素、单位也对，就返回 null，否则返回原因。</summary>
    public static string? FindProblem(string quote, decimal value, NoticeNutrient nutrient)
    {
        var text = WithoutServings(Plain(quote));
        var found = Numbers().Matches(text).Where(m => Number(m.Value) == value).ToList();
        if (found.Count == 0) return "The number is not in the quoted words.";
        found = found.Where(m => About(text, m) == nutrient).ToList();
        if (found.Count == 0) return "The quoted words do not clearly connect this number to this nutrient.";
        var unit = nutrient is NoticeNutrient.Sodium or NoticeNutrient.Calcium ? "mg" : "g";
        found = found.Where(m => UnitOf(text, m) == unit).ToList();
        if (found.Count == 0) return $"The unit is not clearly {unit}.";
        if (found.All(m => IsDifference(text, m))) return "The notice gives a difference here, not the new amount.";
        return found.All(m => IsDifference(text, m) || Vague().IsMatch(text[..m.Index])) ? "The notice does not give an exact amount." : null;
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

    /// <summary>
    /// 这个数字说的是哪种营养素。先看紧跟在后面的（"10 g de sucres"），再看写在前面、离得最近的，前面没有就看后面第一个。
    /// 最近的是纤维、蛋白质这类不处理的营养素，就返回 null。
    /// </summary>
    private static NoticeNutrient? About(string text, Match number)
    {
        var words = NutrientWords(text);
        if (words.Count == 0) return null;
        // "10 g sugars" 没有 of，和 "Sodium 500 mg Sugars 10 g" 分不清，所以只在整句先写数字时才算。
        var next = Next().Match(After(text, number));
        if (next.Success && (next.Groups["of"].Success || Numbers().Match(text).Index < words[0].Index))
            foreach (var w in words)
                if (w.Index == number.Index + number.Length + next.Length) return w.Nutrient;
        var before = words.Where(w => w.Index < number.Index).ToList();
        return before.Count > 0 ? before[^1].Nutrient : words[0].Nutrient;
    }

    private static List<(NoticeNutrient? Nutrient, int Index, int End)> NutrientWords(string text) =>
        Nutrients.SelectMany(n => n.Words.Matches(text).Select(m => ((NoticeNutrient?)n.Nutrient, m.Index, m.Index + m.Length)))
            .Concat(OtherNutrients().Matches(text).Select(m => ((NoticeNutrient?)null, m.Index, m.Index + m.Length))).OrderBy(w => w.Index).ToList();

    private static string After(string text, Match m) => text[(m.Index + m.Length)..];

    /// <summary>紧跟在数字后面的单位；没有就看表格标题里的；再没有就看后面第一个（"13 to 11 g" 里的 13）。</summary>
    private static string? UnitOf(string text, Match number)
    {
        var after = After(text, number);
        var next = Unit().Match(after);
        return next.Success && after[..next.Index].Trim() == "" ? UnitName(next.Value) : HeaderUnit(text, number) ?? (next.Success ? UnitName(next.Value) : null);
    }

    /// <summary>写在营养素名称后面的单位，例如 "Sodium (mg)"。百分比不用它。</summary>
    private static string? HeaderUnit(string text, Match number)
    {
        var name = NutrientWords(text).LastOrDefault(w => w.Index < number.Index);
        return name.Nutrient is not null && !Percent().IsMatch(After(text, number)) && Header().Match(text[name.End..number.Index]) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static bool IsDifference(string text, Match number)
    {
        var after = After(text, number);
        return MoreOrLess().IsMatch(after) || DownBy().IsMatch(text[..number.Index]) || (ChangedBy().IsMatch(text[..number.Index]) && !ThenTo().IsMatch(after)); // "réduit de 13 g à 11 g" 不是差别
    }

    private static string UnitName(string unit) => unit.ToLowerInvariant() switch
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
    /// <summary>自己的单位，或者和后面的数字共用一个。</summary>
    [GeneratedRegex(@"(?i)^\s*(?:mg|g)\b|^\s*(?:to|and|or|à|et|ou|-|–|->|→)\s*\d+(?:[.,]\d+)?\s*(?:mg|g)\b")] private static partial Regex OwnUnit();
    [GeneratedRegex(@"^\s*%")] private static partial Regex Percent();
    [GeneratedRegex(@"(?i)^[^\d|:;.]{0,30}?(?:[(\[,]\s*|\b(?:in|en)\s+)(mg|g)\b")] private static partial Regex Header();
    [GeneratedRegex(@"(?i)^\s*(?:mg|g)?\s*(?:(?:to|instead of|rather than|à|au lieu de|plutôt que|->|→)\s*\d+(?:[.,]\d+)?\s*(?:mg|g)?\s*)?(?:(?<of>\b(?:of|de)\s+|\bd'))?(?:total\s+)?")]
    private static partial Regex Next();
    [GeneratedRegex(@"(?i)\b(?:fib(?:re|er)s?|prot(?:ein|éine)s?|carbohydrates?|glucides?|cholest[eé]rol|potassium|iron|fer|magn[eé]sium|zinc|vitamine?s?|calories?|kcal)\b|(?<!\b(?:saturated|trans)\s+)(?<!-)\bfats?\b(?!-)|\b(?:lipides?|(?:matières )?gras(?:ses)?)\b(?!\s+(?:satur|trans))")]
    private static partial Regex OtherNutrients();
    /// <summary>"took out 3 g"、"une baisse de 3 g"、"-3 g"。</summary>
    [GeneratedRegex(@"(?i)(?:\b(?:remov(?:e|ed|es|ing)|t(?:ake|ook|aking) out|cut(?:ting)?)|\b(?:réd\w+|dimin\w+|baiss\w+|abaiss\w+|augment\w+|hausse)\b[^.;:\d]{0,40}\bde|\b(?:retir|enlev|enlèv|retranch)\w*)\s+(?:(?:about|around|environ)\s+)?$|(?:^|[\s(])[-−+]$")]
    private static partial Regex ChangedBy();
    [GeneratedRegex(@"(?i)\b(?:by|down|up)\s+(?:(?:about|around)\s+)?$")] private static partial Regex DownBy();
    [GeneratedRegex(@"(?i)^\s*(?:mg|g|%)?\s*(?:(?:of|de)\s+\w+\s+)?(?:less|fewer|lower|more|higher|de moins|de plus|en moins|en plus)\b")] private static partial Regex MoreOrLess();
    [GeneratedRegex(@"(?i)^\s*(?:mg|g)?\s*(?:to|à)\s+\d")] private static partial Regex ThenTo();
    [GeneratedRegex(@"(?i)(?:\b(?:about|around|approximately|approx\.?|roughly|nearly|almost|less than|more than|under|below|at most|at least|environ|près de|moins de|plus de|au plus|au moins)\s+|[~≈<>≤≥]\s*)$")] private static partial Regex Vague();
    [GeneratedRegex(@"(?i)(?<!\w)(mg|mcg|µg|kg|g|milligram(me)?s?|gram(me)?s?)(?!\w)|%")] private static partial Regex Unit();
    [GeneratedRegex(@"(?i)(?<n>\d+(?:[.,]\d+)?)\s*(?<u>g|ml)[\s-]+(?:servings?|portions?)\b|\b(?:servings?|portions?)\s+(?:sizes?\s+)?(?:of|de)\s+(?<n>\d+(?:[.,]\d+)?)\s*(?<u>g|ml)\b|\b(?:servings?|portions?)\s*\((?:[^()]*[^()\d.,])?(?<n>\d+(?:[.,]\d+)?)\s*(?<u>g|ml)\s*\)")]
    private static partial Regex ServingAmount();
    [GeneratedRegex(@"(?i)\bserving size|\b(taille|grosseur|format) (de |d'une )(la )?portion|\bportion indiquée")] private static partial Regex ServingSize();
    [GeneratedRegex(@"(?i)(?<n>\d+(?:[.,]\d+)?)\s*(?<u>g|ml)\b")] private static partial Regex SizeAmount();
}
