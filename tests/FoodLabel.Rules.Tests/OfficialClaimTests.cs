namespace FoodLabel.Rules.Tests;

/// <summary>官方说明：Health Canada 包装正面营养标志指南 8.1。</summary>
public class OfficialClaimTests
{
    [Theory]
    // 饱和脂肪：第 18、19、21 项禁止，第 20 项允许
    [InlineData(ClaimSubject.FreeOfSaturatedFattyAcids, Nutrient.SaturatedFat, false)]
    [InlineData(ClaimSubject.LowInSaturatedFattyAcids, Nutrient.SaturatedFat, false)]
    [InlineData(ClaimSubject.LowerInSaturatedFattyAcids, Nutrient.SaturatedFat, false)]
    [InlineData(ClaimSubject.ReducedInSaturatedFattyAcids, Nutrient.SaturatedFat, true)]
    // 糖：第 37、37.1、39、40 项禁止，第 38 项允许
    [InlineData(ClaimSubject.FreeOfSugars, Nutrient.Sugars, false)]
    [InlineData(ClaimSubject.LowInSugars, Nutrient.Sugars, false)]
    [InlineData(ClaimSubject.LowerInSugars, Nutrient.Sugars, false)]
    [InlineData(ClaimSubject.NoAddedSugars, Nutrient.Sugars, false)]
    [InlineData(ClaimSubject.ReducedInSugars, Nutrient.Sugars, true)]
    // 钠：第 31、32、34、35 项禁止，第 33 项允许
    [InlineData(ClaimSubject.FreeOfSodium, Nutrient.Sodium, false)]
    [InlineData(ClaimSubject.LowInSodium, Nutrient.Sodium, false)]
    [InlineData(ClaimSubject.LowerInSodium, Nutrient.Sodium, false)]
    [InlineData(ClaimSubject.NoAddedSodium, Nutrient.Sodium, false)]
    [InlineData(ClaimSubject.ReducedInSodium, Nutrient.Sodium, true)]
    // 标志列出的是别的营养素：允许
    [InlineData(ClaimSubject.LowInSodium, Nutrient.SaturatedFat, true)]
    // lean 和 extra lean 不算饱和脂肪的宣传语
    [InlineData(ClaimSubject.Lean, Nutrient.SaturatedFat, true)]
    [InlineData(ClaimSubject.ExtraLean, Nutrient.SaturatedFat, true)]
    public void Claim_on_front_with_symbol(ClaimSubject claim, Nutrient inSymbol, bool allowed)
    {
        var check = ClaimRestrictions.CheckAgainstSymbol(claim, onPrincipalDisplayPanel: true, [inSymbol]);

        Assert.Equal(allowed ? CheckResult.Pass : CheckResult.Fail, check.Result);
        Assert.NotEmpty(check.Citations);
    }
}
