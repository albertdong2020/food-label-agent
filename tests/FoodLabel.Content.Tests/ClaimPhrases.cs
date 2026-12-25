using System.Text.RegularExpressions;
using FoodLabel.Rules;

namespace FoodLabel.Content.Tests;

/// <summary>
/// 官方表里钠（第 31 至 36 项）和糖（第 37、37.1、40 项）的措辞，用来检查我们自己写的数据。这不是 agent 认宣传语的方法。
/// 不包括带数字的措辞（例如 "contains only (number) mg of sodium per serving"），数据里不要用。
/// </summary>
internal static class ClaimPhrases
{
    public static readonly (ClaimSubject Subject, string[] English, string[] French)[] Clear =
    [
        (ClaimSubject.FreeOfSodium,
            ["sodium-free", "free of sodium", "no sodium", "without sodium", "contains no sodium", "salt-free", "free of salt", "no salt", "without salt"],
            ["sans sodium", "aucun sodium", "ne contient pas de sodium", "sans sel", "aucun sel", "ne contient pas de sel"]),
        (ClaimSubject.LowInSodium,
            ["low sodium", "low in sodium", "low source of sodium", "little sodium", "low salt", "low in salt", "little salt"],
            ["faible teneur en sodium", "pauvre en sodium", "peu de sodium", "hyposodique", "faible teneur en sel", "pauvre en sel", "peu de sel", "peu salé"]),
        (ClaimSubject.ReducedInSodium,
            ["reduced sodium", "reduced in sodium", "sodium-reduced", "reduced salt", "reduced in salt", "salt-reduced"],
            ["teneur réduite en sodium", "teneur réduite en sel"]),
        (ClaimSubject.NoAddedSodium,
            ["unsalted", "without added salt", "no salt added", "no added salt", "without added sodium", "no sodium added", "no added sodium"],
            ["non additionné de sel", "sans sel ajouté", "aucune addition de sel", "non salé", "aucun sel ajouté", "non additionné de sodium", "sans sodium ajouté", "aucun sodium ajouté"]),
        (ClaimSubject.LightlySalted,
            ["lightly salted", "salted lightly"],
            ["légèrement salé", "salé légèrement"]),
        (ClaimSubject.FreeOfSugars,
            ["sugar-free", "free of sugar", "no sugar", "without sugar", "contains no sugar", "sugarless"],
            ["sans sucre", "aucun sucre", "ne contient pas de sucre"]),
        (ClaimSubject.LowInSugars,
            ["low sugar", "low in sugar", "little sugar"],
            ["faible teneur en sucre", "pauvre en sucre", "peu de sucre"]),
        (ClaimSubject.NoAddedSugars,
            ["no sugar added", "no added sugar", "without added sugar"],
            ["non additionné de sucre", "sans sucre ajouté", "aucune addition de sucre"])
    ];

    /// <summary>同时属于"减少"和"较低"两项（第 33、34 项，或第 38、39 项），只看文字分不清。</summary>
    public static readonly (string[] English, string[] French) Ambiguous =
    (
        ["less sodium", "lower sodium", "lower in sodium", "less salt", "lower salt", "lower in salt",
            "less sugar", "lower sugar", "lower in sugar"],
        ["moins de sodium", "teneur plus faible en sodium", "plus pauvre en sodium", "moins de sel", "moins salé", "teneur plus faible en sel", "plus pauvre en sel",
            "moins de sucre", "moins sucré", "teneur plus faible en sucre", "plus pauvre en sucre"]
    );

    public static IReadOnlyList<ClaimSubject> Find(string text, bool french)
    {
        // 长的措辞先找，找到就去掉，免得 "no sodium added" 又被当成 "no sodium"。
        var phrases = Clear.SelectMany(c => (french ? c.French : c.English).Select(p => (c.Subject, Phrase: p)))
            .OrderByDescending(x => x.Phrase.Length);
        List<ClaimSubject> found = [];
        foreach (var (subject, phrase) in phrases)
        {
            var remaining = Regex.Replace(text, Pattern(phrase), " ", RegexOptions.IgnoreCase);
            if (remaining != text) found.Add(subject);
            text = remaining;
        }
        return found.Distinct().ToList();
    }

    public static bool HasAmbiguous(string text, bool french) =>
        (french ? Ambiguous.French : Ambiguous.English).Any(p => Regex.IsMatch(text, Pattern(p), RegexOptions.IgnoreCase));

    private static string Pattern(string phrase) => $@"(?<!\w){Regex.Escape(phrase)}(?!\w)";
}
