using FoodLabel.Content;
using FoodLabel.Rules;

namespace FoodLabel.McpServer;

public sealed record NutrientReport(
    Nutrient Nutrient, Outcome Outcome, decimal? PercentDailyValue, string Explanation, bool InFrontSymbol, IReadOnlyList<string> Rules);

public sealed record ClaimReport(ClaimSubject Claim, CheckResult Result, string Explanation, IReadOnlyList<string> Rules);

public sealed record ExemptionReport(
    Nutrient Nutrient, ExemptionResult Result, string Explanation, IReadOnlyList<string> Rules);

/// <param name="ShownInEnglish">null 表示代码不能判断，要由人看。</param>
public sealed record AllergenReport(
    AllergenSource Source, bool? ShownInEnglish, bool? ShownInFrench, string EnglishName, string FrenchName, IReadOnlyList<CitationReport> Citations);

public sealed record CitationReport(string Rule, string Reference, string Quote, string Url);

/// <param name="ThresholdPercent">达到每日值的百分之多少就需要标志。</param>
/// <param name="Exemptions">达到门槛的营养素能不能豁免。目前只检查酸奶。</param>
/// <param name="MissingFromSymbol">应该列在正面标志里、但没有列出的营养素。已扣除豁免的和要人判断的。</param>
/// <param name="SymbolNeedsHumanReview">达到门槛、没有列出，但代码不能确定是否豁免。</param>
/// <param name="SodiumClaimConditions">这个食品本身能不能用"无钠""低钠"。产品文字里有没有写这些话，不在这里判断。</param>
/// <param name="ClaimsNotAllowedOnFront">和现在的正面标志冲突，或者不能用在幼儿产品上的宣传语。</param>
/// <param name="ClaimsNotAllowedOnceSymbolIsAdded">现在不冲突，但补上缺少的标志以后就不能放在正面的宣传语。</param>
/// <param name="CheckedElsewhere">这里没有检查、但可以用别的办法检查的项目。agent 的流程会自己处理，所以和 NotChecked 分开。</param>
/// <param name="Citations">上面各项 Rules 编号对应的官方原文。</param>
public sealed record LabelRuleReport(
    string ProductId,
    int? ThresholdPercent,
    IReadOnlyList<NutrientReport> Nutrients,
    IReadOnlyList<ExemptionReport> Exemptions,
    IReadOnlyList<Nutrient> MissingFromSymbol,
    IReadOnlyList<Nutrient> SymbolNeedsHumanReview,
    IReadOnlyList<ClaimReport> SodiumClaimConditions,
    IReadOnlyList<ClaimReport> ClaimsNotAllowedOnFront,
    IReadOnlyList<ClaimReport> ClaimsNotAllowedOnceSymbolIsAdded,
    IReadOnlyList<string> NotChecked,
    IReadOnlyList<string> CheckedElsewhere,
    IReadOnlyList<CitationReport> Citations);

/// <summary>把第 1 阶段的规则用在一个产品上。所有数字都由规则代码算，这里只整理结果。</summary>
public static class LabelRuleChecker
{
    public static LabelRuleReport Check(Product product)
    {
        var assessment = NutritionSymbolCalculator.Assess(product.ToProductFacts());
        var displayed = product.FrontSymbolNutrients;
        var exemptions = product.CheckExemptions(assessment);
        List<Nutrient> With(ExemptionResult result) => exemptions.Where(e => e.Result == result).Select(e => e.Nutrient).ToList();

        var unclear = With(ExemptionResult.NeedsHumanReview).Except(displayed).ToList();
        var missing = assessment.NutrientsMeetingThreshold.Except(displayed).Except(With(ExemptionResult.Exempt)).Except(unclear).ToList();

        ClaimCheck[] conditions = [SodiumClaimRules.CheckFree(product.ToSodiumFacts()), SodiumClaimRules.CheckLow(product.ToSodiumFacts())];

        var restrictions = Conflicts(displayed)
            .Concat(Enum.GetValues<ClaimSubject>().Select(c => ClaimRestrictions.CheckIntendedConsumer(c, product.IntendedFor)))
            .Where(c => c.Result != CheckResult.Pass).ToList();
        var laterRestrictions = Conflicts(missing).Where(c => c.Result != CheckResult.Pass).ToList();

        IEnumerable<ClaimCheck> Conflicts(IReadOnlyList<Nutrient> symbol) =>
            Enum.GetValues<ClaimSubject>().Select(c => ClaimRestrictions.CheckAgainstSymbol(c, onPrincipalDisplayPanel: true, symbol));

        var citations = assessment.Findings.SelectMany(f => f.Citations)
            .Concat(exemptions.SelectMany(e => e.Citations))
            .Concat(conditions.Concat(restrictions).Concat(laterRestrictions).SelectMany(c => c.Citations)).Distinct()
            .Select(c => new CitationReport(c.RuleId, c.Reference, c.Quote, c.Url)).ToList();

        return new LabelRuleReport(
            product.Id,
            assessment.ThresholdPercent,
            assessment.Findings.Select(f => new NutrientReport(
                f.Nutrient, f.Outcome, f.PercentDailyValue, f.Explanation, displayed.Contains(f.Nutrient), RuleIds(f.Citations))).ToList(),
            exemptions.Select(e => new ExemptionReport(e.Nutrient, e.Result, e.Explanation, RuleIds(e.Citations))).ToList(),
            missing,
            unclear,
            conditions.Select(ToReport).ToList(),
            restrictions.Select(ToReport).ToList(),
            laterRestrictions.Select(ToReport).ToList(),
            [
                .. assessment.NotChecked,
                "Claims that compare with a reference food, such as \"reduced\", \"lower\" or \"lightly salted\": the product data has no reference food",
                "The conditions for sugar and saturated fat claims themselves: only conflicts with the symbol are checked",
                "The transition period for reference amounts: the November 2022 version may be used until 2027-12-31, but only the 2024-10-18 version is used here"
            ],
            ["Allergens: use check_allergen_sources. Whether the English and French texts agree: no tool checks this."],
            citations);
    }

    public static IReadOnlyList<AllergenReport> CheckAllergens(Product product, IEnumerable<AllergenSource> sources) =>
        sources.Distinct().Select(product.CheckAllergen).Select(c => new AllergenReport(
            c.Source, c.ShownInEnglish, c.ShownInFrench, c.EnglishName, c.FrenchName,
            c.Citations.Select(q => new CitationReport(q.RuleId, q.Reference, q.Quote, q.Url)).ToList())).ToList();

    private static ClaimReport ToReport(ClaimCheck c) => new(c.Subject, c.Result, c.Explanation, RuleIds(c.Citations));

    private static List<string> RuleIds(IEnumerable<Citation> citations) => citations.Select(c => c.RuleId).Distinct().ToList();
}
