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
        .. from n in Enum.GetValues<Nutrient>()
           from c in Enum.GetValues<IntendedConsumer>()
           select DailyValue(n, c)
    ];

    private static Citation Column(int number, string heading) => new(
        number <= 4 ? "R2" : "R3", $"FDR B.01.350, table, column {number}", heading,
        RegulationsUrl + "page-9.html", "fdr-page-9.html");
}
