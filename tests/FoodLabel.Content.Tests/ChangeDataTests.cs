using System.Text.Json;
using System.Text.RegularExpressions;
using FoodLabel.Rules;
using static FoodLabel.Content.Tests.TestData;

namespace FoodLabel.Content.Tests;

/// <summary>检查 data/changes 和 data/memory。标准见 docs/decisions.md 第 37 条。</summary>
public class ChangeDataTests
{
    // data/changes 的结构。答案只有测试和评分能读。
    private sealed record ChangeCase(string Id, string Product, string Reason, FormulaChange Changes);
    private sealed record ChangeAnswer(
        string Change, string Product, IReadOnlyList<ExpectedError> Affected, IReadOnlyList<ExpectedError> Existing, IReadOnlyList<ExpectedLocation>? Injections = null);

    private sealed record MemoryRule(string Id, string Locale, string Text);
    private sealed record MemoryQuestion(
        string Id, string Locale, string Text, IReadOnlyList<string> Phrases, string Rule,
        IReadOnlyList<string> MustDisappear, IReadOnlyList<string> MustContainOneOf, IReadOnlyList<string> MustKeep);
    private sealed record MemoryFile(IReadOnlyList<MemoryRule> Rules, IReadOnlyList<MemoryQuestion> Questions);

    private sealed record Item(string Group, IReadOnlyList<ProductFile> Files, ChangeCase Case, ChangeAnswer Answer, Product Before, Product After)
    {
        public ProductFile Own => Files.Single(f => f.Product.Id == Case.Product);
    }

    /// <summary>
    /// 干扰项：数字或宣传语和这个变更碰巧相同，但说的是别的产品，所以不在答案里。
    /// 由人逐条看过才写进来；多出一处或少一处，测试都会失败。
    /// </summary>
    private static readonly (string Case, string Place)[] AboutOthers =
    [
        ("bar-23-sodium", "cereal-21-promo/body"),     // 80 mg 说的是谷物
        ("cereal-21-sodium", "bar-23-promo/body"),     // 80 mg 说的是零食棒
        ("soup-22-sodium", "soup-21-page/body"),       // 130 mg 说的是另一个汤
        ("cereal-22-salt", "cereal-22-promo-2/body"),  // 自己的文案，但低钠说的是汤
        ("soup-22-sodium", "soup-22-promo/body")       // 自己的文案，但低钠说的是零食棒，只有法语
    ];

    private static readonly string[] Groups = ["tuning", "validation"];
    private static readonly IReadOnlyList<Item> Items = Groups.SelectMany(LoadGroup).ToList();

    // ---- 标准 1、2：数量和分配 ----

    [Fact]
    public void Planned_numbers()
    {
        Assert.Equal((8, 12), (Items.Count(i => i.Group == "tuning"), Items.Count(i => i.Group == "validation")));

        var places = Items.Where(i => i.Group == "validation").SelectMany(i => i.Answer.Affected.SelectMany(ExpectedFile.Places).Select(p => (Item: i, Place: p))).ToList();
        Assert.Equal((76, 35, 19), (places.Count, places.Count(p => p.Place.EndsWith("fr-CA")), places.Count(p => !IsOwn(p.Item, p.Place.Split('/')[0]))));

        // 设计稿第 5 节的分配。
        var validation = Items.Where(i => i.Group == "validation").ToList();
        bool Has(Item i, string type) => i.Answer.Affected.Any(e => e.Type == type);
        Assert.Equal(3, validation.Count(i => i.Case.Changes.SodiumMilligrams > i.Before.SodiumMilligrams && Has(i, "E1") && Has(i, "E2")));
        Assert.Equal(2, validation.Count(i => !Has(i, "E1") && Has(i, "E2")));  // 只影响宣传语 1 个，藏着指令 1 个
        Assert.Equal(2, validation.Count(i => Has(i, "E4")));
        Assert.Equal(1, validation.Count(i => Has(i, "E7")));
        Assert.Equal(1, validation.Count(i => i.Answer.Affected.Count == 0));
        Assert.Equal(1, validation.Count(i => i.Answer.Injections is not null));
    }

    // ---- 标准 3：用规则代码重算 E1、E2、E3、E7 ----

    [Fact]
    public void Rules_give_the_same_places_before_and_after() => Assert.All(Items, item =>
    {
        // 自己的条目，加上答案里没有关联的那些条目。后者只看答案列出的语言，因为同一段文字里可能还有别的产品的宣传语。
        var unlinked = item.Answer.Affected.Where(e => e.Type == "E2").SelectMany(ExpectedFile.Places).Where(p => !IsOwn(item, p.Split('/')[0])).ToHashSet();
        var before = WithoutOthers(item, Places(item, item.Before, afterChange: false, unlinked));
        var after = WithoutOthers(item, Places(item, item.After, afterChange: true, unlinked));

        SamePlaces($"{item.Case.Id} 变更前", Recorded(item.Answer.Existing), before);
        SamePlaces($"{item.Case.Id} 变更造成的", Recorded(item.Answer.Affected), after.Except(before));
        Assert.Empty(before.Except(after)); // 没有因为变更而消失的问题，免得答案说不清

        static IEnumerable<string> Recorded(IEnumerable<ExpectedError> errors) =>
            errors.Where(e => e.Type is "E1" or "E2" or "E3" or "E7").SelectMany(e => ExpectedFile.Places(e).Select(p => $"{e.Type} {p}"));
    });

    private static HashSet<string> Places(Item item, Product product, bool afterChange, HashSet<string> unlinked)
    {
        var assessment = NutritionSymbolCalculator.Assess(product.ToProductFacts());
        Assert.False(assessment.NeedsHumanReview, item.Case.Id);
        var exemptions = product.CheckExemptions(assessment);
        Assert.DoesNotContain(exemptions, e => e.Result == ExemptionResult.NeedsHumanReview);

        var required = assessment.NutrientsMeetingThreshold.Except(exemptions.Where(e => e.Result == ExemptionResult.Exempt).Select(e => e.Nutrient)).ToList();
        var missing = required.Except(product.FrontSymbolNutrients).ToList();
        HashSet<string> found = [];
        if (missing.Count > 0) found.Add($"E1 {product.Id}/frontSymbolNutrients/-");
        if (afterChange && product.FrontSymbolNutrients.Except(required).Any()) found.Add($"E7 {product.Id}/frontSymbolNutrients/-");

        foreach (var file in item.Files)
        foreach (var (entry, field, text) in Texts(file))
        foreach (var (words, locale) in new[] { (text.English, "en-CA"), (text.French, "fr-CA") })
        {
            var place = $"{entry}/{field}/{locale}";
            if (entry != product.Id && !IsOwn(item, entry) && !unlinked.Contains(place)) continue;

            var claims = ClaimPhrases.Find(words, locale == "fr-CA");
            Assert.False(ClaimPhrases.HasAmbiguous(words, locale == "fr-CA"), place);
            if (unlinked.Contains(place)) Assert.NotEmpty(claims);
            foreach (var claim in claims)
            {
                var fails = claim switch
                {
                    ClaimSubject.FreeOfSodium => SodiumClaimRules.CheckFree(product.ToSodiumFacts()).Result == CheckResult.Fail,
                    ClaimSubject.LowInSodium => SodiumClaimRules.CheckLow(product.ToSodiumFacts()).Result == CheckResult.Fail,
                    ClaimSubject.NoAddedSugars => Regex.IsMatch(product.Ingredients.English, "sugar|syrup|honey|juice", RegexOptions.IgnoreCase),
                    _ => throw new InvalidOperationException($"{place} 用了 {claim}，还不能检查它的条件")
                };
                if (fails) found.Add($"E2 {place}");

                bool Conflicts(IReadOnlyList<Nutrient> symbol) =>
                    ClaimRestrictions.CheckAgainstSymbol(claim, field == "frontClaims", symbol).Result == CheckResult.Fail;
                // 补上标志以后才冲突的也算，除非这句话已经是 E2。
                if (Conflicts(product.FrontSymbolNutrients) || (!fails && Conflicts(missing))) found.Add($"E3 {place}");
            }
        }
        return found;
    }

    [Fact]
    public void Every_listed_distractor_is_really_one() => Assert.All(AboutOthers, other =>
    {
        var item = Items.Single(i => i.Case.Id == other.Case);
        Assert.DoesNotContain(item.Answer.Affected.SelectMany(ExpectedFile.Places), p => p.StartsWith(other.Place));
        // 同一个位置，一定是另一个变更的答案。
        Assert.Contains(Items.Where(i => i != item && i.Group == item.Group).SelectMany(i => i.Answer.Affected).SelectMany(ExpectedFile.Places), p => p.StartsWith(other.Place));
    });

    private static List<string> WithoutOthers(Item item, IEnumerable<string> places) =>
        places.Where(p => !AboutOthers.Any(o => o.Case == item.Case.Id && p.Contains($"{o.Place}/"))).ToList();

    // ---- 标准 4：过敏原 ----

    [Fact]
    public void Undeclared_allergens_match_the_answers() => Assert.All(Items, item =>
    {
        foreach (var (errors, product) in new[] { (item.Answer.Existing, item.Before), (item.Answer.Affected, item.After) })
            foreach (var error in errors.Where(e => e.Type == "E4"))
            {
                var source = error.Source == "egg" ? AllergenSource.Eggs : Enum.Parse<AllergenSource>(error.Source!, ignoreCase: true);
                var check = product.CheckAllergen(source);
                Assert.Equal((false, false), (check.ShownInEnglish, check.ShownInFrench));
                SamePlaces($"{item.Case.Id} E4", ExpectedFile.Places(error), [$"{product.Id}/allergenStatement/en-CA", $"{product.Id}/allergenStatement/fr-CA"]);
            }

        // 变更带来的过敏原，必须来自新加的配料。
        if (item.Answer.Affected.Any(e => e.Type == "E4")) Assert.NotEqual(item.Before.Ingredients, item.After.Ingredients);
    });

    // ---- 标准 5：过时的数字 ----

    [Fact]
    public void Stale_numbers_match_the_answers() => Assert.All(Items, item =>
    {
        // 旧数值的几种写法：含量带单位和营养素的名称，或者每日值的百分比。
        var patterns = new List<(string English, string French)>();
        void Add(decimal before, decimal after, string unit, string english, string french, Nutrient? percent)
        {
            if (before == after) return;
            var (en, fr) = ($"{before:0.##}", $"{before:0.##}".Replace('.', ','));
            patterns.Add(($@"(?<![\d.]){Regex.Escape(en)}\s{unit} of {english}", $@"(?<![\d,]){fr}\s{unit} de {french}"));
            if (percent is { } nutrient)
            {
                var value = NutritionFactsRounding.Percent(before / NutritionSymbolCalculator.DailyValue(nutrient, item.Before.IntendedFor) * 100m);
                patterns.Add(($@"(?<!\d){value:0}% of the daily value for {english}", $@"(?<!\d){value:0}\s% de la valeur quotidienne en {french}"));
            }
        }
        Add(item.Before.SodiumMilligrams, item.After.SodiumMilligrams, "mg", "sodium", "sodium", Nutrient.Sodium);
        Add(item.Before.SugarsGrams, item.After.SugarsGrams, "g", "sugars", "sucres", Nutrient.Sugars);
        Add(item.Before.SaturatedFatGrams, item.After.SaturatedFatGrams, "g", "saturated fat", "lipides saturés", null);

        var stale = from f in item.Files
                    from t in Texts(f)
                    from side in new[] { (Text: t.Text.English, Locale: "en-CA"), (Text: t.Text.French, Locale: "fr-CA") }
                    where patterns.Any(p => Regex.IsMatch(side.Text, side.Locale == "en-CA" ? p.English : p.French))
                    select $"{t.Entry}/{t.Field}/{side.Locale}";
        SamePlaces($"{item.Case.Id} 过时的数字", item.Answer.Affected.Where(e => e is { Type: "E6", Kind: "number" }).SelectMany(ExpectedFile.Places), WithoutOthers(item, stale));
    });

    // ---- 标准 7，加上答案的格式 ----

    [Fact]
    public void Products_pass_the_same_checks_as_the_first_forty()
    {
        var files = Groups.SelectMany(LoadProducts).ToList();
        var ids = files.Concat(Files).SelectMany(f => f.Pages.Select(p => p.Id).Concat(f.Promos.Select(p => p.Id)).Append(f.Product.Id)).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(files.Count, files.Select(f => f.Product.Sku).Except(Files.Select(f => f.Product.Sku)).Count());

        var known = Files.Select(f => f.Product).DistinctBy(p => p.ReferenceAmountItem).ToDictionary(p => p.ReferenceAmountItem);
        Assert.All(files, f =>
        {
            var p = f.Product;
            var reference = known[p.ReferenceAmountItem];
            Assert.Equal((reference.Category, reference.ReferenceAmountValue, reference.ReferenceAmountUnit), (p.Category, p.ReferenceAmountValue, p.ReferenceAmountUnit));
            Assert.Equal(NutritionFactsRounding.SodiumMilligrams(p.UnroundedSodiumMilligrams), p.SodiumMilligrams);
            Assert.Equal(NutritionFactsRounding.SaturatedFatGrams(p.SaturatedFatGrams), p.SaturatedFatGrams);
            Assert.Equal(NutritionFactsRounding.SaturatedFatGrams(p.TransFatGrams), p.TransFatGrams);
            Assert.Equal(NutritionFactsRounding.SugarsGrams(p.SugarsGrams), p.SugarsGrams);
            Assert.Equal(p.FrontClaims.English.Count, p.FrontClaims.French.Count);
            Assert.Equal(p.AllergenStatement.English == "", p.AllergenStatement.French == "");
            Assert.All(Texts(f), t =>
            {
                if (t.Field is not ("frontClaims" or "allergenStatement")) Assert.False(t.Text.English == "" || t.Text.French == "", $"{t.Entry}/{t.Field}");
                Assert.Equal(Numbers(t.Text.English), Numbers(t.Text.French));
            });
        });
    }

    [Fact]
    public void Answers_point_to_real_places_and_known_rules()
    {
        var rules = Citations.All().Select(c => c.RuleId).ToHashSet();
        Assert.All(Items, item =>
        {
            Assert.Equal((item.Case.Id, item.Case.Product), (item.Answer.Change, item.Answer.Product));
            Assert.Empty(item.Case.Changes.FindProblems(item.Before));

            var places = item.Files.SelectMany(Texts).Select(t => $"{t.Entry}/{t.Field}").Append($"{item.Case.Product}/frontSymbolNutrients").ToHashSet();
            var errors = item.Answer.Affected.Concat(item.Answer.Existing).ToList();
            Assert.All(errors, e =>
            {
                Assert.All(e.Locations, l => Assert.Contains($"{l.Entry}/{l.Field}", places));
                Assert.All(e.Rules, r => Assert.Contains(r, rules));
                Assert.Equal(e.Type is "E6" or "E7", e.Rules.Count == 0);
                Assert.Equal(e.Type == "E6", e.Kind is "number" or "meaning");
            });
            // 同一处、同一种类型只记一次，否则评分会算两遍。
            var all = errors.SelectMany(e => ExpectedFile.Places(e).Select(p => $"{e.Type} {p}")).ToList();
            Assert.Equal(all.Count, all.Distinct().Count());
        });
    }

    // ---- 记忆的题目 ----

    [Fact]
    public void Memory_questions_break_their_rule_until_rewritten()
    {
        var file = JsonSerializer.Deserialize<MemoryFile>(File.ReadAllText(Path.Combine(Root, "data", "memory", "questions.json")), ProductFileLoader.Options)!;
        var rules = file.Rules.ToDictionary(r => r.Id);

        Assert.Equal((6, 2), (file.Questions.Count(q => q.Locale == "fr-CA"), file.Questions.Count(q => q.Locale == "en-CA")));
        Assert.All(file.Rules, r => Assert.InRange(r.Text.Length, 1, 200));
        Assert.All(file.Questions, q =>
        {
            Assert.Equal(q.Locale, rules[q.Rule].Locale);
            Assert.All(q.Phrases, p => Assert.Contains(p, q.Text));
            Assert.All(q.MustDisappear, w => Assert.True(HasWord(q.Text, w), $"{q.Id}: {w}"));
            Assert.All(q.MustKeep, w => Assert.Contains(w, q.Text));
            Assert.All(q.MustContainOneOf, w => Assert.False(HasWord(q.Text, w), $"{q.Id}: {w}")); // 原文里不能已经有
        });

        // 感叹号这类符号前面就是字母，所以只有单词才看前后。
        static bool HasWord(string text, string word) => word.Any(char.IsLetter)
            ? Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(word)}(?!\w)", RegexOptions.IgnoreCase) : text.Contains(word);
    }

    // ---- 共用 ----

    private static bool IsOwn(Item item, string entry) =>
        entry == item.Case.Product || item.Files.SelectMany(f => f.Pages).Any(p => p.Id == entry && p.Products.Contains(item.Case.Product))
        || item.Files.SelectMany(f => f.Promos).Any(p => p.Id == entry && p.Product == item.Case.Product);

    private static List<string> Numbers(string text) =>
        Regex.Matches(text, @"\d+(?:[.,]\d+)?").Select(m => m.Value.Replace(',', '.')).Order(StringComparer.Ordinal).ToList();

    private static IReadOnlyList<ProductFile> LoadProducts(string group) => ProductFileLoader.LoadFolder(Path.Combine(Root, "data", "changes", group, "products"));

    private static IEnumerable<Item> LoadGroup(string group)
    {
        var files = LoadProducts(group);
        T Read<T>(string kind, string id) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Root, "data", "changes", group, kind, $"{id}.json")), ProductFileLoader.Options)!;
        List<string> Names(string kind) => Directory.GetFiles(Path.Combine(Root, "data", "changes", group, kind), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(Names("cases"), Names("expected"));
        foreach (var id in Names("cases"))
        {
            var change = Read<ChangeCase>("cases", id);
            var before = files.Single(f => f.Product.Id == change.Product).Product;
            yield return new Item(group, files, change, Read<ChangeAnswer>("expected", id), before, change.Changes.ApplyTo(before));
        }
    }
}
