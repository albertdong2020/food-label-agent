namespace FoodLabel.Rules;

/// <summary>就算食品符合宣传语的条件，这些情况下也不能写。</summary>
public static class ClaimRestrictions
{
    /// <summary>C4：和包装正面营养标志的冲突，FDR B.01.503(1.1)。</summary>
    /// <param name="onPrincipalDisplayPanel">宣传语是否在主展示面（包装正面）。这条规则只管主展示面。</param>
    /// <param name="nutrientsInSymbol">主展示面的标志上列出的营养素。</param>
    public static ClaimCheck CheckAgainstSymbol(
        ClaimSubject claim, bool onPrincipalDisplayPanel, IReadOnlyCollection<Nutrient> nutrientsInSymbol)
    {
        var nutrient = RelatedNutrient(claim);

        if (!onPrincipalDisplayPanel) return Pass("The claim is not on the principal display panel");
        if (nutrient is null || !nutrientsInSymbol.Contains(nutrient.Value)) return Pass("The symbol does not list this nutrient");
        if (IsReducedIn(claim)) return Pass("\"Reduced in\" is an exception");

        return new ClaimCheck(claim, CheckResult.Fail, "The front-of-package symbol already lists the same nutrient",
            [Citations.ClaimSymbolConflict, Citations.ClaimSymbolExceptions], []);

        ClaimCheck Pass(string why) => new(claim, CheckResult.Pass, why,
            [Citations.ClaimSymbolConflict, Citations.ClaimSymbolExceptions], []);
    }

    /// <summary>C5：只给 4 岁以下幼儿的产品，FDR B.01.503(2)。</summary>
    public static ClaimCheck CheckIntendedConsumer(ClaimSubject claim, IntendedConsumer? intendedFor)
    {
        var (result, why) = intendedFor switch
        {
            null => (CheckResult.NeedsHumanReview, "The intended consumer is unknown"),
            IntendedConsumer.ChildrenAndOrAdults => (CheckResult.Pass, "The product is not only for young children"),
            _ when claim is ClaimSubject.NoAddedSodium or ClaimSubject.NoAddedSugars => (CheckResult.Pass, "This claim is allowed on products for young children"),
            _ => (CheckResult.Fail, "This claim is not allowed on products only for children under 4")
        };
        return new ClaimCheck(claim, result, why, [Citations.ClaimsForYoungChildren], []);
    }

    private static bool IsReducedIn(ClaimSubject claim) => claim is
        ClaimSubject.ReducedInSaturatedFattyAcids or ClaimSubject.ReducedInSodium or ClaimSubject.ReducedInSugars;

    private static Nutrient? RelatedNutrient(ClaimSubject claim) => claim switch
    {
        ClaimSubject.FreeOfSaturatedFattyAcids or ClaimSubject.LowInSaturatedFattyAcids
            or ClaimSubject.ReducedInSaturatedFattyAcids or ClaimSubject.LowerInSaturatedFattyAcids => Nutrient.SaturatedFat,

        ClaimSubject.FreeOfSodium or ClaimSubject.LowInSodium or ClaimSubject.ReducedInSodium
            or ClaimSubject.LowerInSodium or ClaimSubject.NoAddedSodium or ClaimSubject.LightlySalted => Nutrient.Sodium,

        ClaimSubject.FreeOfSugars or ClaimSubject.LowInSugars or ClaimSubject.ReducedInSugars
            or ClaimSubject.LowerInSugars or ClaimSubject.NoAddedSugars => Nutrient.Sugars,

        // 指南 8.1：lean 和 extra lean 看的是总脂肪，不算饱和脂肪的宣传语。
        ClaimSubject.Lean or ClaimSubject.ExtraLean => null,

        _ => throw new ArgumentOutOfRangeException(nameof(claim))
    };
}
