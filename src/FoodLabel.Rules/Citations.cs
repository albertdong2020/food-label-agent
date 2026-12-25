namespace FoodLabel.Rules;

/// <param name="Quote">官方原文，一字不改。测试会到下载的网页里逐字查找。</param>
/// <param name="SourceFile">docs/sources/2026-12-24 里的文件名。</param>
public sealed record Citation(string RuleId, string Reference, string Quote, string Url, string SourceFile);

public static class Citations
{
    private const string RegulationsUrl = "https://laws-lois.justice.gc.ca/eng/regulations/C.R.C.,_c._870/";

    private const string GuideUrl =
        "https://www.canada.ca/en/health-canada/services/food-nutrition/legislation-guidelines/guidance-documents/front-package-nutrition-symbol-labelling-industry.html";

    private const string DailyValuesUrl =
        "https://www.canada.ca/en/health-canada/services/technical-documents-labelling-requirements/table-daily-values/nutrition-labelling.html";

    private const string ClaimsTableUrl =
        "https://www.canada.ca/en/health-canada/services/technical-documents-labelling-requirements/table-permitted-nutrient-content-statements-claims/table-document.html";

    public static readonly Citation Basis = new(
        "R1", "FDR B.01.350(2)",
        "the percentage of the daily value for the nutrient is calculated on the basis of the amount of the nutrient, by weight, per serving of stated size or per reference amount, whichever is greater.",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation PreparedFoodBasis = new(
        "R1b", "FDR B.01.350(3)",
        "the reference amount applicable to the product only refers to the food in its prepared form, the percentage of the daily value for the nutrient is calculated on the basis of the amount of the nutrient, by weight, per serving of stated size.",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation PreparedFoodThreshold = new(
        "R1b", "FDR B.01.350(4)",
        "is determined on the basis of the product’s serving of stated size rather than its reference amount.",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation Threshold = new(
        "R2", "FDR B.01.350(1)(b)",
        "the amount of the nutrient, calculated as a percentage of the daily value, meets or exceeds the applicable threshold set out in columns 2 to 7 of that table.",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    // 表里的每一栏：栏目标题就是这一档的适用条件。
    public static readonly Citation Column2 = Column(2, "Prepackaged product with a reference amount greater than 30 g or 30 mL, unless the product is described in column 4");
    public static readonly Citation Column3 = Column(3, "Prepackaged product with a reference amount of 30 g or 30 mL or less");
    public static readonly Citation Column4 = Column(4, "Prepackaged main dish with a reference amount of 200 g or more");
    public static readonly Citation Column5 = Column(5, "Prepackaged product with a reference amount greater than 30 g or 30 mL, unless the product is described in column 7");
    public static readonly Citation Column6 = Column(6, "Prepackaged product with a reference amount of 30 g or 30 mL or less");
    public static readonly Citation Column7 = Column(7, "Prepackaged main dish with a reference amount of 170 g or more");

    public static readonly Citation SaturatedFatOnly = new(
        "R5", "FOP guide, 4.2",
        "the % DV must be calculated using only the saturated fat content of the food. Trans fat content is not included.",
        GuideUrl, "fop-guide.html");

    public static readonly Citation Rounding = new(
        "R6", "FOP guide, 4.3",
        "regulated parties should apply rounding rules that exist for calculating the % DV declared in the NFt.",
        GuideUrl, "fop-guide.html");

    public static readonly Citation RoundingChoice = new(
        "R6", "FOP guide, Appendix 1, Example C, footnote 1",
        "the unrounded content of saturated fat and of sugars per reference amount were used for the calculation, however rounded content is also permitted. The rounded content of sodium was used in accordance with the NFt rounding rules.",
        GuideUrl, "fop-guide.html");

    public static readonly Citation SodiumAmountRounding = new(
        "R6", "FDR B.01.401, table, item 8, column 4",
        "if it is more than 140 mg, to the nearest multiple of 10 mg.",
        RegulationsUrl + "page-10.html", "fdr-page-10.html");

    public static readonly Citation PercentRounding = new(
        "R6", "FDR B.01.401, table, column 4",
        "in all other cases, to the nearest multiple of 1%.",
        RegulationsUrl + "page-10.html", "fdr-page-10.html");

    public static readonly Citation SodiumFree = Claim("C1", 31,
        "less than 5 mg of sodium per reference amount and serving of stated size; or (b) less than 5 mg of sodium per serving of stated size, if the food is a prepackaged meal.");

    public static readonly Citation SodiumLow = Claim("C2", 32,
        "140 mg or less of sodium per reference amount and serving of stated size and, if the reference amount is 30 g or 30 mL or less, per 50 g");

    public static readonly Citation SodiumLowMeal = Claim("C2", 32,
        "140 mg or less of sodium per 100 g, if the food is a prepackaged meal.");

    public static readonly Citation SodiumReduced = Claim("C3", 33,
        "The food is processed, formulated, reformulated or otherwise modified so that it contains at least 25% less sodium");

    public static readonly Citation SodiumReducedReference = Claim("C3", 33,
        "The similar reference food does not meet the conditions set out in column 2 of item 32 for the subject \"low in sodium or salt\" set out in column 1.");

    public static readonly Citation ClaimSymbolConflict = new(
        "C4", "FDR B.01.503(1.1)",
        "no person shall, on the principal display panel of a prepackaged product, make a statement or claim that is set out in column 4 of the Table of Permitted Nutrient Content Statements and Claims and that relates to a nutrient that is referred to in a nutrition symbol that appears on the panel unless it is a statement or claim respecting one of the following subjects",
        RegulationsUrl + "page-17.html", "fdr-page-17.html");

    public static readonly Citation ClaimSymbolExceptions = new(
        "C4", "FDR B.01.503(1.1)(a) to (c)",
        "(a) “reduced in saturated fatty acids”, set out in item 20; (b) “reduced in sodium or salt”, set out in item 33; or (c) “reduced in sugars”, set out in item 38.",
        RegulationsUrl + "page-17.html", "fdr-page-17.html");

    public static readonly Citation ClaimsForYoungChildren = new(
        "C5", "FDR B.01.503(2)",
        "no person shall, on the label of or in any advertisement for a food that is intended solely for children under four years of age, make a statement or claim set out in column 4 of the Table of Permitted Nutrient Content Statements and Claims unless",
        RegulationsUrl + "page-17.html", "fdr-page-17.html");

    public static readonly Citation AllergenSource = new(
        "A1", "FDR B.01.010.1(2)",
        "If a food allergen or gluten is present in a prepackaged product, the source of the food allergen or gluten, as the case may be, must be shown on the label of the product in (a) the list of ingredients; or (b) in a food allergen source, gluten source and added sulphites statement.",
        RegulationsUrl + "section-B.01.010.1.html", "fdr-allergens.html");

    public static readonly Citation YogurtExemption = new(
        "X1", "FDR B.01.350(9)",
        "Subsection (1) does not apply, in respect of saturated fat and sugars, to prepackaged products that are cheese or yogurt – including drinkable yogurt – that are made from dairy products, kefir or buttermilk unless",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation YogurtExemptionCalcium = new(
        "X1", "FDR B.01.350(12)(b)",
        "have a reference amount greater than 30 g or 30 mL and contain 15% or more of the daily value for calcium per serving of stated size or per reference amount, whichever is greater.",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation YogurtCalciumSmall = new(
        "X1", "FDR B.01.350(12)(a)",
        "have a reference amount of 30 g or 30 mL or less and contain 10% or more of the daily value for calcium per serving of stated size or per reference amount, whichever is greater; or",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation YogurtSaturatedFatIngredients = new(
        "X1", "FDR B.01.350(9)(a)",
        "in the case of saturated fat, the product contains an ingredient, other than any of the following ingredients, that contains saturated fat:",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation YogurtSugarsIngredients = new(
        "X1", "FDR B.01.350(9)(b)",
        "in the case of sugars, the product contains an ingredient, other than any of the following ingredients, that contains sugars or the product contains any of the following ingredients to which sugars have been added:",
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    public static readonly Citation YogurtLowerCalcium = new(
        "X2", "FOP guide, 5.3.2.2",
        "extends the eligibility for this exemption to products that contain ≥ 5% DV calcium per serving or reference amount, whichever is greater, regardless of the product’s reference amount.",
        GuideUrl, "fop-guide.html");

    public static readonly Citation YogurtNoSodiumExemption = new(
        "X1", "FOP guide, 5.3.2.2",
        "There is no conditional exemption from sodium for yogurt, kefir and buttermilk.",
        GuideUrl, "fop-guide.html");

    public static readonly Citation YogurtExampleSugars = new(
        "X1", "FOP guide, 5.3.2.2",
        "such as the milk chocolate chips and the shredded coconut preparation, triggers the loss of the exemption for sugars.",
        GuideUrl, "fop-guide.html");

    public static readonly Citation YogurtExampleSaturatedFat = new(
        "X1", "FOP guide, 5.3.2.2",
        "such as the milk chocolate chips and shredded coconut preparation, triggers the loss of the exemption for saturated fat",
        GuideUrl, "fop-guide.html");

    /// <summary>第 2 栏是 1 至未满 4 岁幼儿，第 3 栏是其他人。</summary>
    public static Citation CalciumDailyValue(IntendedConsumer consumer) => new(
        "X1", $"Table of Daily Values, Part 2, item 2, column {(consumer == IntendedConsumer.ChildrenOneToUnderFourOnly ? 2 : 3)}",
        "Calcium 260 mg 700 mg 1300 mg", DailyValuesUrl, "daily-values.html");

    public static Citation DailyValue(Nutrient nutrient, IntendedConsumer consumer)
    {
        var column = consumer == IntendedConsumer.ChildrenOneToUnderFourOnly ? 2 : 3;
        var (item, quote) = nutrient switch
        {
            Nutrient.SaturatedFat => (2, "Sum of saturated fatty acids and trans fatty acids 10 g 20 g"),
            Nutrient.Sugars => (4, "Sugars 50 g 100 g"),
            Nutrient.Sodium => (6, "Sodium 1200 mg 2300 mg"),
            _ => throw new ArgumentOutOfRangeException(nameof(nutrient))
        };
        return new Citation("R4", $"Table of Daily Values, Part 1, item {item}, column {column}", quote,
            DailyValuesUrl, "daily-values.html");
    }

    /// <summary>所有引用，给测试逐条核对用。</summary>
    public static IEnumerable<Citation> All() =>
    [
        Basis, PreparedFoodBasis, PreparedFoodThreshold, Threshold,
        Column2, Column3, Column4, Column5, Column6, Column7,
        SaturatedFatOnly, Rounding, RoundingChoice, SodiumAmountRounding, PercentRounding,
        SodiumFree, SodiumLow, SodiumLowMeal, SodiumReduced, SodiumReducedReference,
        ClaimSymbolConflict, ClaimSymbolExceptions, ClaimsForYoungChildren, AllergenSource,
        YogurtExemption, YogurtExemptionCalcium, YogurtCalciumSmall, YogurtSaturatedFatIngredients, YogurtSugarsIngredients,
        YogurtLowerCalcium, YogurtNoSodiumExemption, YogurtExampleSugars, YogurtExampleSaturatedFat,
        CalciumDailyValue(IntendedConsumer.ChildrenAndOrAdults), CalciumDailyValue(IntendedConsumer.ChildrenOneToUnderFourOnly),
        .. from n in Enum.GetValues<Nutrient>()
           from c in Enum.GetValues<IntendedConsumer>()
           select DailyValue(n, c)
    ];

    private static Citation Column(int number, string heading) => new(
        number <= 4 ? "R2" : "R3", $"FDR B.01.350, table, column {number}", heading,
        RegulationsUrl + "page-9.html", "fdr-page-9.html");

    private static Citation Claim(string ruleId, int item, string quote) => new(
        ruleId, $"Table of Permitted Nutrient Content Statements and Claims, item {item}, column 2", quote,
        ClaimsTableUrl, "claims-table.html");
}
