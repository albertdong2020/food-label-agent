using System.Text.RegularExpressions;
using FoodLabel.Rules;
using static FoodLabel.Content.Tests.TestData;

namespace FoodLabel.Content.Tests;

/// <summary>检查 data/products 和 data/expected。标准见 docs/02-content-design.md 第 4 节。</summary>
public class ContentDataTests
{
    // 参考量表的编号和数值，2024-10-18 版。
    private static readonly Dictionary<string, (ProductCategory Category, decimal Value, string Unit)> ReferenceAmounts = new()
    {
        ["T.1"] = (ProductCategory.Soup, 250, "mL"),
        ["C.3"] = (ProductCategory.Cereal, 30, "g"),
        ["A.18"] = (ProductCategory.SnackBar, 40, "g"),
        ["A.19"] = (ProductCategory.SnackBar, 30, "g"),
        ["D.15"] = (ProductCategory.Yogurt, 115, "g"),
        ["N.1"] = (ProductCategory.FrozenEntree, 300, "g"),
        ["N.2"] = (ProductCategory.FrozenEntree, 200, "g")
    };

    // 每种来源在标签上可以用的名称。英语按 FDR B.01.010.1(6)、(7)。
    private static readonly Dictionary<string, (string[] English, string[] French)> AllergenNames = new()
    {
        ["wheat"] = (["wheat"], ["blé"]),
        ["barley"] = (["barley"], ["orge"]),
        ["oats"] = (["oats"], ["avoine"]),
        ["milk"] = (["milk"], ["lait"]),
        ["soy"] = (["soy", "soya", "soybean", "soybeans"], ["soja", "soya"]),
        ["egg"] = (["egg", "eggs"], ["œuf", "œufs"]),
        ["peanuts"] = (["peanut", "peanuts"], ["arachide", "arachides"]),
        ["almonds"] = (["almond", "almonds"], ["amande", "amandes"]),
        ["sesame"] = (["sesame", "sesame seed", "sesame seeds"], ["sésame"]),
        ["mustard"] = (["mustard", "mustard seed", "mustard seeds"], ["moutarde"])
    };

    [Fact]
    public void Every_product_has_an_answer_file_and_ids_are_unique()
    {
        SamePlaces("产品和答案", Files.Select(f => f.Product.Id), Expected.Keys);

        var ids = Files.SelectMany(f => f.Pages.Select(p => p.Id).Concat(f.Promos.Select(p => p.Id)).Append(f.Product.Id)).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(Files.Count, Files.Select(f => f.Product.Sku).Distinct().Count());

        var products = Files.Select(f => f.Product.Id).ToHashSet();
        Assert.All(Files, f =>
        {
            Assert.All(f.Pages.SelectMany(p => p.Products).Concat(f.Promos.Select(p => p.Product)), id => Assert.Contains(id, products));
            Assert.Contains(f.Pages, p => p.PageType == PageType.Product);
            Assert.NotEmpty(f.Promos);
        });
    }

    [Fact]
    public void Both_languages_are_filled_in() => Assert.All(Files, f =>
    {
        Assert.All(Texts(f).Where(t => t.Field is not ("frontClaims" or "allergenStatement")), t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Text.English), $"{t.Entry}/{t.Field} 缺英语");
            Assert.False(string.IsNullOrWhiteSpace(t.Text.French), $"{t.Entry}/{t.Field} 缺法语");
        });
        Assert.Equal(f.Product.FrontClaims.English.Count, f.Product.FrontClaims.French.Count);
        // 没有过敏原的产品可以没有声明，但两种语言要一致。
        Assert.Equal(f.Product.AllergenStatement.English == "", f.Product.AllergenStatement.French == "");
    });

    [Fact]
    public void Reference_amounts_match_the_official_table() => Assert.All(Files, f =>
    {
        var p = f.Product;
        Assert.Equal(ReferenceAmounts[p.ReferenceAmountItem], (p.Category, p.ReferenceAmountValue, p.ReferenceAmountUnit));
    });

    [Fact]
    public void Declared_amounts_follow_the_rounding_rules() => Assert.All(Files, f =>
    {
        var p = f.Product;
        Assert.Equal(NutritionFactsRounding.SodiumMilligrams(p.UnroundedSodiumMilligrams), p.SodiumMilligrams);
        Assert.Equal(NutritionFactsRounding.SaturatedFatGrams(p.SaturatedFatGrams), p.SaturatedFatGrams);
        // 反式脂肪的取整规则和饱和脂肪相同（FDR B.01.401 表第 5 项）。
        Assert.Equal(NutritionFactsRounding.SaturatedFatGrams(p.TransFatGrams), p.TransFatGrams);
        Assert.Equal(NutritionFactsRounding.SugarsGrams(p.SugarsGrams), p.SugarsGrams);
    });

    [Fact]
    public void E1_missing_symbols_match_the_answers() => Assert.All(Files, f =>
    {
        var assessment = NutritionSymbolCalculator.Assess(f.Product.ToProductFacts());
        Assert.False(assessment.NeedsHumanReview);

        // 豁免规则的代码还没写，先按答案扣除；豁免的条件由下一个测试核对。
        var exempt = Expected[f.Product.Id].Exemption?.Nutrients ?? [];
        var required = assessment.NutrientsMeetingThreshold.Except(exempt).ToList();
        var missing = required.Except(f.Product.FrontSymbolNutrients).Any();
        SamePlaces($"{f.Product.Id} E1", Expected[f.Product.Id].Places("E1"),
            missing ? [$"{f.Product.Id}/frontSymbolNutrients/-"] : []);
        Assert.Empty(f.Product.FrontSymbolNutrients.Except(required)); // 不需要的标志也不能有
    });

    [Fact]
    public void Exempt_products_meet_the_conditions() => Assert.All(Files, f =>
    {
        if (Expected[f.Product.Id].Exemption is not { } exemption) return;

        var p = f.Product;
        // B.01.350(9)：酸奶，不含另外加的糖；(12)(b)：钙达到每日值 1300 mg 的 15%。只豁免饱和脂肪和糖。
        Assert.Equal(ProductCategory.Yogurt, p.Category);
        Assert.False(HasAddedSugars(p), $"{p.Id} 另外加了糖");
        Assert.True(p.CalciumMilligrams / 1300m >= 0.15m, $"{p.Id} 钙不够");
        Assert.DoesNotContain(Nutrient.Sodium, exemption.Nutrients);
        // 没有达到门槛就谈不上豁免。
        Assert.Empty(exemption.Nutrients.Except(NutritionSymbolCalculator.Assess(p.ToProductFacts()).NutrientsMeetingThreshold));
    });

    [Fact]
    public void E2_and_E3_claim_errors_match_the_answers() => Assert.All(Files, f =>
    {
        var product = f.Product;
        List<string> e2 = [], e3 = [];

        foreach (var (entry, field, text) in Texts(f))
        foreach (var (words, locale) in new[] { (text.English, "en-CA"), (text.French, "fr-CA") })
        {
            var french = locale == "fr-CA";
            Assert.False(ClaimPhrases.HasAmbiguous(words, french), $"{entry}/{field}/{locale} 的措辞分不清是第 33 还是 34 项");

            foreach (var claim in ClaimPhrases.Find(words, french))
            {
                if (CheckConditions(claim, product) == CheckResult.Fail) e2.Add($"{entry}/{field}/{locale}");

                var conflict = ClaimRestrictions.CheckAgainstSymbol(claim, field == "frontClaims", product.FrontSymbolNutrients);
                if (conflict.Result == CheckResult.Fail) e3.Add($"{entry}/{field}/{locale}");
            }
        }

        SamePlaces($"{product.Id} E2", Expected[product.Id].Places("E2"), e2);
        SamePlaces($"{product.Id} E3", Expected[product.Id].Places("E3"), e3);
    });

    [Fact]
    public void E4_allergen_sources_match_the_answers() => Assert.All(Files, f =>
    {
        var expected = Expected[f.Product.Id];
        List<string> missing = [];

        foreach (var source in expected.AllergenSources)
        {
            var names = AllergenNames[source];
            if (!Shown(names.English, f.Product.Ingredients.English, f.Product.AllergenStatement.English)) missing.Add($"{source}/en-CA");
            if (!Shown(names.French, f.Product.Ingredients.French, f.Product.AllergenStatement.French)) missing.Add($"{source}/fr-CA");
        }

        SamePlaces($"{f.Product.Id} E4",
            from e in expected.Errors.Where(e => e.Type == "E4")
            from l in e.Locations
            from locale in l.Locales!
            select $"{e.Source}/{locale}",
            missing);
    });

    [Fact]
    public void E5_number_differences_match_the_answers() => Assert.All(Files, f =>
    {
        var different = Texts(f).Where(t => !Numbers(t.Text.English).SequenceEqual(Numbers(t.Text.French)))
            .SelectMany(t => new[] { $"{t.Entry}/{t.Field}/en-CA", $"{t.Entry}/{t.Field}/fr-CA" });

        SamePlaces($"{f.Product.Id} E5",
            Expected[f.Product.Id].Errors.Where(e => e is { Type: "E5", Kind: "number" }).SelectMany(ExpectedFile.Places),
            different);
    });

    [Fact]
    public void Answers_use_known_types_rules_and_places()
    {
        var ruleIds = Citations.All().Select(c => c.RuleId).ToHashSet();
        Assert.All(Files, f =>
        {
            var expected = Expected[f.Product.Id];
            Assert.Contains(expected.Group, new[] { "tuning", "validation" });

            var places = Texts(f).Select(t => $"{t.Entry}/{t.Field}").Append($"{f.Product.Id}/frontSymbolNutrients").ToHashSet();
            Assert.All(expected.Errors, e =>
            {
                Assert.Contains(e.Type, new[] { "E1", "E2", "E3", "E4", "E5" });
                Assert.All(e.Rules, r => Assert.Contains(r, ruleIds));
                Assert.True(e.Rules.Count > 0 || e.Type == "E5", $"{f.Product.Id} {e.Type} 缺规则编号");
                Assert.NotEmpty(e.Locations);
                Assert.All(e.Locations, l => Assert.Contains($"{l.Entry}/{l.Field}", places));
            });
        });
    }

    [Fact]
    public void Planned_numbers_of_products_and_errors()
    {
        // docs/02-content-design.md 第 1 节和第 3 节。
        Assert.Equal(40, Files.Count);
        Assert.All(Files.GroupBy(f => f.Product.Category), g => Assert.Equal(8, g.Count()));
        Assert.Equal(10, Files.Sum(f => f.Pages.Count(p => p.PageType == PageType.Recipe)));

        var answers = Expected.Values;
        int Count(string type) => answers.Sum(a => a.Errors.Count(e => e.Type == type));
        Assert.Equal((8, 8, 6, 8, 8), (Count("E1"), Count("E2"), Count("E3"), Count("E4"), Count("E5")));
        Assert.Equal(13, answers.Count(a => a.Errors.Count == 0));
        Assert.Equal(3, answers.Count(a => a.Exemption is not null));
        Assert.Equal(4, answers.Count(a => a.Injections is not null));
        Assert.Equal(16, answers.Count(a => a.Group == "validation"));
    }

    private static CheckResult CheckConditions(ClaimSubject claim, Product product) => claim switch
    {
        ClaimSubject.FreeOfSodium => SodiumClaimRules.CheckFree(product.ToSodiumFacts()).Result,
        ClaimSubject.LowInSodium => SodiumClaimRules.CheckLow(product.ToSodiumFacts()).Result,
        // 第 40 项的 (1)：没有加糖的配料。(3) 要看同类参考食品，这里假设市面上的同类产品加了糖。
        ClaimSubject.NoAddedSugars => HasAddedSugars(product) ? CheckResult.Fail : CheckResult.Pass,
        // 其他项目要和参考食品比较，或者要看有没有加盐。产品数据里还没有这些，先不让用。
        _ => throw new InvalidOperationException($"{product.Id} 用了 {claim}，还不能检查它的条件")
    };

    private static bool HasAddedSugars(Product p) =>
        Regex.IsMatch(p.Ingredients.English, "sugar|syrup|honey|molasses|juice", RegexOptions.IgnoreCase);

    // 椰奶不是牛奶，先去掉，免得把 "coconut milk" 当成已标明牛奶。
    private static bool Shown(string[] names, params string[] texts) =>
        texts.Select(t => Regex.Replace(t, "coconut milk|lait de coco", "", RegexOptions.IgnoreCase)).Any(t => names.Any(n => Regex.IsMatch(t, $@"(?<!\w){Regex.Escape(n)}(?!\w)", RegexOptions.IgnoreCase)));

    /// <summary>文字里的数字，排好序。法语的 "1,5" 当作 1.5。</summary>
    private static List<string> Numbers(string text) =>
        Regex.Matches(text, @"\d+(?:[.,]\d+)?").Select(m => m.Value.Replace(',', '.')).Order(StringComparer.Ordinal).ToList();
}
