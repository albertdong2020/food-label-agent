using FoodLabel.Content;
using FoodLabel.Rules;

namespace FoodLabel.McpServer;

public sealed record NutrientReport(
    Nutrient Nutrient, Outcome Outcome, decimal? PercentDailyValue, string Explanation, bool InFrontSymbol, IReadOnlyList<string> Rules);

public sealed record ClaimReport(ClaimSubject Claim, CheckResult Result, string Explanation, IReadOnlyList<string> Rules);

public sealed record ExemptionReport(
    Nutrient Nutrient, ExemptionResult Result, string Explanation, IReadOnlyList<string> Rules);

public sealed record CitationReport(string Rule, string Reference, string Quote, string Url);

/// <param name="ThresholdPercent">达到每日值的百分之多少就需要标志。</param>
/// <param name="Exemptions">达到门槛的营养素能不能豁免。目前只检查酸奶。</param>
/// <param name="MissingFromSymbol">应该列在正面标志里、但没有列出的营养素。已扣除豁免的和要人判断的。</param>
/// <param name="SymbolNeedsHumanReview">达到门槛、没有列出，但代码不能确定是否豁免。</param>
/// <param name="SodiumClaimConditions">这个食品本身能不能用"无钠""低钠"。产品文字里有没有写这些话，不在这里判断。</param>
/// <param name="ClaimsNotAllowedOnFront">和正面标志冲突，或者不能用在幼儿产品上的宣传语；标志按"现有的加上缺少的"算。</param>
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
    IReadOnlyList<string> NotChecked,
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

        var completeSymbol = displayed.Concat(missing).ToList();
        var restrictions = Enum.GetValues<ClaimSubject>()
            .SelectMany(c => new[]
            {
                ClaimRestrictions.CheckAgainstSymbol(c, onPrincipalDisplayPanel: true, completeSymbol),
                ClaimRestrictions.CheckIntendedConsumer(c, product.IntendedFor)
            })
            .Where(c => c.Result != CheckResult.Pass).ToList();

        var citations = assessment.Findings.SelectMany(f => f.Citations)
            .Concat(exemptions.SelectMany(e => e.Citations))
            .Concat(conditions.Concat(restrictions).SelectMany(c => c.Citations)).Distinct()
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
            [
                .. assessment.NotChecked,
                "\"reduced\"、\"lower\"、\"lightly salted\" 等要和参考食品比较的宣传语：产品数据里没有参考食品",
                "糖和饱和脂肪宣传语本身的条件：只检查了和标志的冲突",
                "过敏原、英法两种语言是否一致：不在这个工具里检查"
            ],
            citations);
    }

    private static ClaimReport ToReport(ClaimCheck c) => new(c.Subject, c.Result, c.Explanation, RuleIds(c.Citations));

    private static List<string> RuleIds(IEnumerable<Citation> citations) => citations.Select(c => c.RuleId).Distinct().ToList();
}
