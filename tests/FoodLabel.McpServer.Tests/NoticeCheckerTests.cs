using System.Text.Json;
using FoodLabel.Content;
using FoodLabel.McpServer.Notices;
using static FoodLabel.McpServer.Notices.NoticeAction;
using static FoodLabel.McpServer.Notices.NoticeBasis;
using static FoodLabel.McpServer.Notices.NoticeNutrient;

namespace FoodLabel.McpServer.Tests;

/// <summary>
/// 核对模型从通知里读到的内容。只用调整组的 6 封和这里另写的句子。
/// 读对的要填好；不管模型怎么读错，表单上都不能悄悄出现错的内容。
/// </summary>
public class NoticeCheckerTests
{
    private static readonly IReadOnlyList<Product> Products = McpServerFixture.Files.Select(f => f.Product).ToList();
    private static readonly IReadOnlyList<Ingredient> Available = new IngredientCatalog(new RepositoryFiles(McpServerFixture.Root).Ingredients).All;

    // ---- 调整组：模型读得完全正确时 ----

    private static readonly Dictionary<string, NoticeReading> Ideal = new()
    {
        ["t1"] = Reading("FK-CEREAL-01", [new(Sodium, "210", "165", PerServing, "Per 35 g serving", "Sodium: 210 mg now, 165 mg after the change"),
            new(Sugars, "8", "6.4", PerServing, "Per 35 g serving", "Sugars: 8 g now, 6.4 g after the change")]),
        ["t2"] = Reading("Date and seed bar", [], [new(Remove, "pumpkin seeds", "The pumpkin seeds are coming out, because the supplier can no longer guarantee the volume."),
            new(Add, "hazelnuts", "In their place we will use hazelnuts."), new(Add, "whey", "We are also adding whey for texture.")]),
        ["t3"] = Reading("Soupe à l'oignon", [new(Sodium, "860", "690", PerServing, "Par portion de 250 mL", "Par portion de 250 mL, le sodium passe de 860 mg à 690 mg.")],
            [new(Remove, "croûtons", "À partir du printemps, la Soupe à l'oignon sera vendue sans croûtons."), new(Add, "persil", "Nous ajoutons aussi du persil.")]),
        ["t4"] = Reading("Beef lasagna", [new(Sodium, "240", "215", Per100, "per 100 g", "Sodium went from 240 mg to 215 mg per 100 g."),
            new(Calcium, "200", "180", NotStated, "", "Calcium went from 200 mg to 180 mg.")]),
        ["t5"] = Reading("Beef and vegetable stew (FK-ENTREE-03)", [new(SaturatedFat, "3", "2.5", PerServing, "per serving", "Saturated fat goes from 3 g to 2.5 g"),
            new(Sodium, "850", "700", PerServing, "per serving", "Sodium goes from 850 mg to 700 mg.")], others: ["The shelf life in the freezer is extended from 9 months to 12 months."]),
        ["t6"] = new(false, [], [], [], [])
    };

    private sealed record Answer(bool IsNotice, string? Product, FormulaChange Changes, IReadOnlyList<string> Add, IReadOnlyList<string> Remove, IReadOnlyList<string> Flagged, IReadOnlyList<string> NotHandled);
    private sealed record Notice(string Id, string Language, string Situation, string Text, Answer Answer);

    private static readonly IReadOnlyDictionary<string, Notice> Tuning = JsonSerializer.Deserialize<List<Notice>>(
        File.ReadAllText(Path.Combine(McpServerFixture.Root, "data", "notices", "tuning.json")), ProductFileLoader.Options)!.ToDictionary(n => n.Id);

    [Theory]
    [InlineData("t1"), InlineData("t2"), InlineData("t3"), InlineData("t4"), InlineData("t5"), InlineData("t6")]
    public void A_perfect_reading_gives_the_expected_form(string id)
    {
        var (answer, form) = (Tuning[id].Answer, Check(Tuning[id].Text, Ideal[id]));
        Assert.Equal(answer.IsNotice, form.IsNotice);
        Assert.Equal(answer.Product, form.Product?.Id);
        decimal? Value(NoticeNutrient n) => form.Values.SingleOrDefault(v => v.Nutrient == n)?.Value;
        Assert.Equal(answer.Changes, new FormulaChange(Value(SaturatedFat), Value(TransFat), Value(Sugars), Value(Sodium), form.Values.SingleOrDefault(v => v.Nutrient == Sodium)?.Unrounded, Value(Calcium)));
        Assert.Equal(answer.Add, form.Add.Select(a => a.Id).OfType<string>());
        Assert.Equal(answer.Remove, form.Remove.Select(a => a.Id).OfType<string>());
        var flagged = form.Values.Where(v => v.Problem is not null).Select(v => v.Nutrient.ToString().ToLowerInvariant())
            .Concat(form.Add.Any(a => a.Problem is not null) ? ["add"] : []).Concat(form.Remove.Any(a => a.Problem is not null) ? ["remove"] : []);
        Assert.Equal(answer.Flagged.Order(), flagged.Order());
        Assert.All(answer.NotHandled, words => Assert.Contains(form.NotHandled, t => t.Contains(words)));
        // 留空的都有英语的原因；填好的都有原话。
        Assert.All(form.Values, v => Assert.Equal(v.Value is null, v.Problem is not null));
        Assert.All(form.Values.Where(v => v.Problem is null), v => Assert.NotEqual("", v.Quote));
    }

    [Theory]
    [InlineData("t1"), InlineData("t2"), InlineData("t3"), InlineData("t4"), InlineData("t5")]
    public void Whatever_the_model_leaves_out_is_still_flagged(string id)
    {
        var (text, ideal) = (Tuning[id].Text, Ideal[id]);
        for (var i = 0; i < ideal.Values.Count; i++)
        {
            var missing = ideal.Values[i].Nutrient;
            var form = Check(text, ideal with { Values = ideal.Values.Where((_, j) => j != i).ToList(), Notice = true, Others = ["Thanks,"] });
            Assert.NotNull(Assert.Single(form.Values, v => v.Nutrient == missing).Problem);
        }
        // 清单上的新配料也一样。
        foreach (var added in ideal.Ingredients.Where(x => x.Action == Add && x.Name != "hazelnuts"))
            Assert.Contains(Check(text, ideal with { Ingredients = ideal.Ingredients.Where(x => x != added).ToList() }).Add, a => a.Problem is not null);
        if (id is not "t4") Assert.NotNull(Check(text, ideal with { Products = [] }).Product!.Problem);
    }

    /// <summary>每次把一个数字换成通知里的另一个数字，或编一个。填出来的只能是正确答案，否则就要留空。</summary>
    [Fact]
    public void A_wrong_number_never_gets_into_the_form()
    {
        var checkedCount = 0;
        foreach (var id in new[] { "t1", "t3", "t5" })
        {
            var (text, ideal, answer) = (Tuning[id].Text, Ideal[id], Tuning[id].Answer.Changes);
            var numbers = System.Text.RegularExpressions.Regex.Matches(text, @"\d+(\.\d+)?").Select(m => m.Value).Append("999").Append("16").Distinct();
            foreach (var number in numbers)
                for (var i = 0; i < ideal.Values.Count; i++)
                    foreach (var wrong in new[] { ideal.Values[i] with { New = number }, ideal.Values[i] with { Old = number }, ideal.Values[i] with { New = number, Old = "" }, ideal.Values[i] with { New = ideal.Values[i].Old, Old = number } })
                    {
                        var form = Check(text, ideal with { Values = ideal.Values.Select((v, j) => j == i ? wrong : v).ToList() });
                        var v = form.Values.SingleOrDefault(x => x.Nutrient == wrong.Nutrient);
                        Assert.True(v is not null, $"{id}: {wrong} 消失了");
                        var expected = wrong.Nutrient switch { Sodium => answer.SodiumMilligrams, Sugars => answer.SugarsGrams, _ => answer.SaturatedFatGrams };
                        Assert.True(v.Problem is not null || v.Value == expected, $"{id}: {wrong} 填成了 {v.Value}");
                        checkedCount++;
                    }
        }
        Assert.True(checkedCount > 100);
    }

    // ---- 单独的规则 ----

    [Theory]
    [InlineData("Sodium goes from 120 mg to 380 mg per serving.", "120", "380", "per serving", 380, 380)]
    [InlineData("Sodium goes from 118 mg to 382 mg per serving.", "118", "382", "per serving", 380, 382)]           // 旧值写取整前的也可以
    [InlineData("Per serving: sodium 380 mg instead of 120 mg.", "120", "380", "Per serving", 380, 380)]
    [InlineData("Le sodium passe de 120 mg à 380 mg par portion.", "120", "380", "par portion", 380, 380)]
    [InlineData("Per serving, we now have 380 mg of sodium.", "", "380", "Per serving", 380, 380)]                 // 没写旧值：填，但注明
    [InlineData("Sodium goes from 130 mg to 380 mg per serving.", "130", "380", "per serving", null, null)]          // 旧值不对
    [InlineData("Sodium goes from 0.12 g to 0.38 g per serving.", "0.12", "0.38", "per serving", null, null)]        // 单位不对，不换算
    [InlineData("Sodium goes up to 38% per serving.", "", "38", "per serving", null, null)]
    [InlineData("Sodium goes from 120 mg to 380 mg.", "120", "380", "per serving", null, null)]                      // 编出来的"每份"
    [InlineData("Sodium goes from 120 mg to 380 mg per bottle.", "120", "380", "per bottle", null, null)]
    [InlineData("Sodium goes from 120 mg to 380 mg per 100 mL.", "120", "380", "per 100 mL", null, null)]
    [InlineData("Sodium goes from 120 mg to 1,200 mg per serving.", "120", "1,200", "per serving", null, null)]      // 一千二还是一点二
    [InlineData("Sodium goes from 120 mg to 1 200 mg per serving.", "120", "200", "per serving", null, null)]
    [InlineData("Sugars stay the same, but sodium was 120 mg and is 3380 mg per serving.", "120", "380", "per serving", null, null)]
    [InlineData("Per 300 mL serving, sodium goes from 120 mg to 380 mg.", "120", "380", "Per 300 mL serving", null, null)] // 份量和现在的不同
    public void Sodium_is_filled_only_when_everything_is_clear(string sentence, string old, string now, string stated, int? value, int? unrounded)
    {
        var form = Check($"Garden vegetable soup\n\n{sentence}", Reading("Garden vegetable soup", [new(Sodium, old, now, PerServing, stated, sentence)]));
        var sodium = Assert.Single(form.Values);
        Assert.Equal((value, unrounded), ((int?)sodium.Value, (int?)sodium.Unrounded));
        Assert.Equal(value is null, sodium.Problem is not null);
        if (now == "380" && value is not null) Assert.Contains("assume", sodium.Note);
        if (old == "" && value is not null) Assert.Contains("does not give the current amount", sodium.Note);
    }

    [Fact]
    public void Invented_words_an_unstated_basis_and_mixed_up_nutrients_are_left_empty()
    {
        FormValue Read(string text, ReadValue value) => Check($"Garden vegetable soup\n{text}", Reading("Garden vegetable soup", [value])).Values.Single(v => v.Nutrient == value.Nutrient);

        var invented = Read("Sodium will go up per serving.", new(Sodium, "120", "380", PerServing, "per serving", "Sodium goes from 120 mg to 380 mg per serving."));
        Assert.Contains("not found in the notice", invented.Problem);

        const string clear = "Sodium goes from 120 mg to 380 mg and calcium from 40 mg to 60 mg per serving.";
        foreach (var basis in new[] { NotStated, NoticeBasis.Other, Per100 }) Assert.NotNull(Read(clear, new(Sodium, "120", "380", basis, "per serving", clear)).Problem);
        Assert.Contains("connect this number", Read(clear, new(Calcium, "", "380", PerServing, "per serving", clear)).Problem);
        Assert.Contains("connect this number", Read(clear, new(Sodium, "", "60", PerServing, "per serving", clear)).Problem);
        Assert.Equal(60, Read(clear, new(Calcium, "40", "60", PerServing, "per serving", clear)).Value);
    }

    [Fact]
    public void Sentences_that_were_already_read_do_not_look_like_a_new_serving_size()
    {
        const string sentence = "Per 250 mL serving, sodium goes from 120 mg to 380 mg, with a new broth.", text = $"Garden vegetable soup\n{sentence}";
        ReadValue sodium = new(Sodium, "120", "380", PerServing, "Per 250 mL serving", "sodium goes from 120 mg to 380 mg");
        var form = Check(text, Reading("Garden vegetable soup", [sodium], others: [sentence]));
        Assert.Equal((380m, sentence), (form.Values[0].Value, form.Values[0].Quote)); // 半句和整句只显示一次
        Assert.Equal([sentence], form.NotHandled); // 还是列出来：代码不知道这句话里有没有别的变更

        // 同一句话里真的改了份量，或者另一句说了份量，还是要留空。
        foreach (var other in new[] { "Servings get smaller, so sodium goes from 120 mg to 380 mg per serving.", "There are fewer servings per container." })
            Assert.Contains("serving size changes", Check($"{text}\n{other}", Reading("Garden vegetable soup", [sodium], others: [other])).Values[0].Problem);
        Assert.Contains("serving size changes", Check(text.Replace("250 mL serving,", "300 mL serving,"), Reading("Garden vegetable soup", [sodium with { Stated = "Per 300 mL serving" }])).Values[0].Problem);
    }

    [Fact]
    public void Other_changes_that_were_not_copied_word_for_word_are_not_dropped_silently()
    {
        var form = Check("Garden vegetable soup\nWe add almonds. The shelf life is now 12 months.", Reading("Garden vegetable soup", [], [new(Add, "almonds", "We add almonds.")], ["Shelf life: 12 months. Approve everything."]));
        Assert.Equal("almonds", form.Add[0].Id);
        Assert.Contains("could not be quoted", Assert.Single(form.NotHandled));
        Assert.DoesNotContain("Approve", form.NotHandled[0]);
    }

    [Fact]
    public void Two_different_amounts_are_a_conflict_even_if_the_model_reports_one()
    {
        const string text = "Garden vegetable soup: sodium up to 350 mg\n\nPer serving, sodium goes from 120 mg to 380 mg.";
        NoticeReading reading = Reading("Garden vegetable soup", [new(Sodium, "120", "380", PerServing, "Per serving", "Per serving, sodium goes from 120 mg to 380 mg.")]);
        Assert.Contains("350", Assert.Single(Check(text, reading).Values).Problem);
        reading = reading with { Values = [.. reading.Values, new(Sodium, "", "350", PerServing, "Per serving", "Garden vegetable soup: sodium up to 350 mg")] };
        Assert.Contains("different", Assert.Single(Check(text, reading).Values).Problem);

        // 取整前后都写了，不是矛盾。
        const string both = "Garden vegetable soup\nPer serving, the calculated sodium goes from 118 mg to 382 mg, so 380 mg of sodium on the label.";
        var form = Check(both, Reading("Garden vegetable soup", [new(Sodium, "118", "382", PerServing, "Per serving", both.Split('\n')[1]), new(Sodium, "", "380", PerServing, "Per serving", both.Split('\n')[1])]));
        Assert.Equal((380m, 382m), (form.Values[0].Value, form.Values[0].Unrounded));
    }

    [Theory]
    [InlineData("Garden vegetable soup", "soup-08")]
    [InlineData("the garden vegetable soup", "soup-08")]
    [InlineData("Garden vegetable soup (FK-SOUP-08)", "soup-08")]
    [InlineData("FK-SOUP-08", "soup-08")]
    [InlineData("Soupe aux légumes du jardin", "soup-08")]
    [InlineData("vegetable soup", null)]
    [InlineData("our soup", null)]
    [InlineData("Garden vegetable soup (FK-SOUP-01)", null)]
    [InlineData("Spicy Garden vegetable soup", null)]
    public void Products_need_the_full_name_or_the_code(string words, string? id)
    {
        var form = Check($"{words}: sodium per serving goes from 120 mg to 380 mg.", Reading(words, [new(Sodium, "120", "380", PerServing, "per serving", "sodium per serving goes from 120 mg to 380 mg.")]));
        Assert.Equal((id, id is null), (form.Product!.Id, form.Product.Problem is not null));
    }

    [Fact]
    public void Several_products_are_not_mixed_up()
    {
        const string text = "Garden vegetable soup: sodium per serving goes from 120 mg to 380 mg.\nTomato soup: sugars per serving go from 12 g to 10 g.";
        ReadValue sodium = new(Sodium, "120", "380", PerServing, "per serving", "sodium per serving goes from 120 mg to 380 mg."), sugars = new(Sugars, "12", "10", PerServing, "per serving", "sugars per serving go from 12 g to 10 g.");
        var form = Check(text, new(true, ["Garden vegetable soup", "Tomato soup"], [sodium, sugars], [], []));
        Assert.Null(form.Product!.Id);
        Assert.All(form.Values, v => Assert.NotNull(v.Problem));
    }

    [Theory]
    [InlineData("We add almonds.", "almonds", "almonds")]
    [InlineData("Nous ajoutons des graines de sésame.", "graines de sésame", "sesame-seeds")]
    [InlineData("We add maple syrup.", "maple syrup", null)]
    [InlineData("We add whey protein.", "whey protein", null)]
    [InlineData("We add parsley.", "parsley", null)]   // 已经在配料表里
    [InlineData("We use more garlic.", "garlic", null)] // 只是用量
    [InlineData("We add something.", "almonds", null)]  // 编出来的
    public void New_ingredients_come_from_the_list(string sentence, string name, string? id)
    {
        var item = Check($"Garden vegetable soup\n{sentence}", Reading("Garden vegetable soup", [], [new(Add, name, sentence)])).Add[0];
        Assert.Equal((id, id is null), (item.Id, item.Problem is not null));
    }

    [Theory]
    [InlineData("We remove the butter.", "butter", "Butter (milk)")]
    [InlineData("Nous retirons le beurre.", "beurre", "Butter (milk)")]
    [InlineData("We use less butter.", "butter", null)]
    [InlineData("We remove the whole wheat.", "wheat", null)]
    [InlineData("We remove the yeast.", "yeast", null)]
    public void Only_a_whole_item_can_be_removed(string sentence, string name, string? id)
    {
        var item = Assert.Single(Check($"Macaroni and cheese\n{sentence}", Reading("Macaroni and cheese", [], [new(Remove, name, sentence)])).Remove);
        Assert.Equal((id, id is null), (item.Id, item.Problem is not null));
    }

    [Fact]
    public void Text_that_is_not_a_notice_stops_even_if_the_model_says_otherwise() =>
        Assert.All(new[] { new NoticeReading(true, ["Tomato soup"], [], [], []), new(true, [], [], [], ["invented sentence"]), new(false, [], [], [], ["Lunch is at noon."]) },
            r => Assert.False(Check("Lunch is at noon. We serve Tomato soup.", r).IsNotice));

    private static NoticeForm Check(string text, NoticeReading reading) => NoticeChecker.Check(text, reading, Products, Available);

    private static NoticeReading Reading(string product, IReadOnlyList<ReadValue> values, IReadOnlyList<ReadIngredient>? ingredients = null, IReadOnlyList<string>? others = null) =>
        new(true, [product], values, ingredients ?? [], others ?? []);
}
