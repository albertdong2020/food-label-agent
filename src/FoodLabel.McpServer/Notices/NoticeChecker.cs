using System.Text.RegularExpressions;
using FoodLabel.Content;
using FoodLabel.Rules;

namespace FoodLabel.McpServer.Notices;

/// <summary>
/// 逐项核对模型从通知里读到的内容，变成给人确认的表单。对不上、没写清楚、前后矛盾的留空并说明原因。
/// 模型漏掉的，代码自己再扫一遍。规则见第 7 阶段设计稿第 3 节和 docs/decisions.md 第 56 条。
/// </summary>
public static partial class NoticeChecker
{
    private const string NotQuoted = "The notice may describe another change that could not be quoted word for word. Please read it again.";
    private const string NotVerbatim = "The quoted words were not found in the notice.";

    public static NoticeForm Check(string notice, NoticeReading reading, IReadOnlyList<Product> products, IReadOnlyList<Ingredient> available)
    {
        var text = new NoticeText(notice);
        var others = reading.Others.Where(text.Has).Select(NoticeText.Plain).Distinct().ToList();
        // 模型说是通知，却什么也没读到：代码自己看到有数值，就还是交给人看。
        var hasAmounts = text.Sentences.Any(s => NoticeText.Amounts(s).Any() || Enum.GetValues<NoticeNutrient>().Any(n => NoticeText.HasPercentChange(s, n)));
        if (reading.Values.Count + reading.Ingredients.Count == 0 && !(reading.Notice && (others.Count > 0 || hasAmounts)))
            return new(false, "This text does not describe a formula change that can be checked here. Nothing was started.", null, [], [], [], []);

        var (product, problem) = FindProduct(text, reading.Products, products);
        var several = problem is not null && reading.Products.Select(w => Resolve(w, products)).Distinct().Count() > 1;

        // 份量变了，通知里的"每份"就是新的份量，和现在的不能比。
        var newSize = product is null ? [] : text.ServingSizes()
            .Where(s => s.Unit.Equals(product.ServingSizeUnit, StringComparison.OrdinalIgnoreCase) && s.Value != product.ServingSizeValue).Select(s => s.Sentence).Distinct().ToList();
        others.AddRange(newSize.Where(s => !others.Any(o => o.Contains(s) || s.Contains(o))));
        var sizeChanges = newSize.Count > 0 || others.Any(ChangesServing);

        // 模型可能把已经读过的数值又抄一遍。那句话里的 "per serving" 只是说按什么算，不是份量变了。
        bool ChangesServing(string other) => NoticeText.SaysServing(
            reading.Values.Any(v => text.Has(v.Quote) && other.Contains(NoticeText.Plain(v.Quote), StringComparison.Ordinal)) ? NoticeText.WithoutBasis(other) : other);

        var values = Enum.GetValues<NoticeNutrient>().Select(n => ReadNutrient(n, text, reading.Values.Where(v => v.Nutrient == n).ToList(), product, products,
            several ? "The notice is about several products. Enter one at a time." : sizeChanges ? "The serving size changes, so this amount cannot be compared with the current one." : null)).OfType<FormValue>().ToList();
        var (add, remove) = ReadIngredients(text, reading.Ingredients, product, products, available);
        // 对不上原话的不显示，但不能悄悄丢掉。
        if (reading.Others.Any(o => o.Trim() != "" && !text.Has(o))) others.Add(NotQuoted);
        return new(true, null, new(product?.Id, product?.Name.English, problem), values, add, remove, others);
    }

    // ---- 产品 ----

    private static (Product? Product, string? Problem) FindProduct(NoticeText text, IReadOnlyList<string> names, IReadOnlyList<Product> products)
    {
        if (names.Count == 0) return (null, "The notice does not say which product changes.");
        if (!names.All(text.Has)) return (null, NotVerbatim);
        var found = names.Select(n => Resolve(n, products)).ToList();
        if (found.Any(p => p is null)) return (null, $"\"{names[found.IndexOf(null)]}\" is not the full name or the code of a product.");
        return found.Distinct().Count() == 1 ? (found[0], null) : (null, "The notice names several products. Choose one at a time.");
    }

    /// <summary>要全名或编号，两样都写时要是同一个产品。只有一部分名称的不猜。</summary>
    private static Product? Resolve(string words, IReadOnlyList<Product> products)
    {
        var plain = NoticeText.Plain(words);
        var code = products.Where(p => NoticeText.HasWords(plain, p.Sku)).ToList();
        if (code.Count > 1) return null;
        var rest = code.Count == 0 ? plain : Regex.Replace(plain, Regex.Escape(code[0].Sku), "", RegexOptions.IgnoreCase);
        rest = Version().Replace(Article().Replace(rest.Trim(' ', '(', ')', ',', ':', ';', '.', '-', '–'), ""), "");
        if (rest == "") return code.SingleOrDefault();
        var named = products.Where(p => Same(rest, p.Name.English) || Same(rest, p.Name.French)).ToList();
        return named.Count == 1 && (code.Count == 0 || code[0] == named[0]) ? named[0] : null;

        static bool Same(string a, string b) => string.Equals(a, NoticeText.Plain(b), StringComparison.OrdinalIgnoreCase);
    }

    // ---- 营养素 ----

    /// <returns>null 表示通知没有提到它要变。</returns>
    private static FormValue? ReadNutrient(
        NoticeNutrient nutrient, NoticeText text, IReadOnlyList<ReadValue> read, Product? product, IReadOnlyList<Product> products, string? blocked)
    {
        List<decimal> current = product is null ? [] : nutrient switch
        {
            NoticeNutrient.SaturatedFat => [product.SaturatedFatGrams],
            NoticeNutrient.TransFat => [product.TransFatGrams],
            NoticeNutrient.Sugars => [product.SugarsGrams],
            NoticeNutrient.Calcium => [product.CalciumMilligrams],
            _ => [product.SodiumMilligrams, product.UnroundedSodiumMilligrams]
        };

        // 代码自己找到的数字，不管模型有没有读到。说的是别的产品的句子不算。
        var sentences = text.Sentences.Where(s => !IsAboutAnother(s, product, products)).ToList();
        var written = sentences.SelectMany(s => NoticeText.Amounts(s).Select(a => (a.Value, a.Nutrient, a.Difference, Sentence: s)))
            .Where(a => a.Nutrient == nutrient && (a.Difference || !current.Contains(a.Value))).ToList();
        var percent = sentences.Where(s => NoticeText.HasPercentChange(s, nutrient)).ToList();
        read = read.Where(v => NoticeText.Number(v.New) is not { } n || !current.Contains(n)).ToList(); // 写着"不变"的
        // 只写了差别的，New 是空的。别处写了新的数值，就用那个。
        if (read.Any(v => v.New.Trim() != "")) read = read.Where(v => v.New.Trim() != "").ToList();
        if (read.Count == 0 && written.Count == 0 && percent.Count == 0) return null;

        var quotes = read.Select(v => NoticeText.Plain(v.Quote)).Where(text.Has).Concat(written.Select(w => w.Sentence)).Concat(read.Count == 0 ? percent : []).Distinct().ToList();
        var quote = string.Join(" / ", quotes.Where(q => !quotes.Any(o => o != q && o.Contains(q, StringComparison.Ordinal)))); // 半句和整句只留整句
        FormValue Blank(string problem) => new(nutrient, null, null, quote, problem, null);

        if (blocked is not null) return Blank(blocked);
        if (read.Count == 0) return Blank("The notice gives an amount here that could not be read as a change.");
        foreach (var v in read)
            if (FindProblem(v, text, current) is { } problem) return Blank(problem);

        var numbers = read.Select(v => NoticeText.Number(v.New)!.Value).Distinct().ToList();
        var known = numbers.Concat(read.Select(v => NoticeText.Number(v.Old)).OfType<decimal>()).ToHashSet();
        // 同时写了取整前后的（412 mg 和标示的 410 mg）不算矛盾。
        var exact = numbers.Count == 1 ? numbers[0] : numbers.Where(n => numbers.All(m => m == n || m == Round(nutrient, n))).Select(n => (decimal?)n).FirstOrDefault();
        if (exact is not { } value) return Blank($"The notice gives different new amounts: {string.Join(" and ", numbers.Select(n => n.ToString("0.##")))}.");
        // 写了差多少的，要和新旧数值对得上。
        var olds = current.Concat(read.Select(v => NoticeText.Number(v.Old)).OfType<decimal>()).ToList();
        if (written.FirstOrDefault(w => w.Difference ? !olds.Any(o => Math.Abs(o - value) == w.Value) : !known.Contains(w.Value) && w.Value != Round(nutrient, value)) is { Sentence: not null } extra)
            return Blank($"The notice also gives {extra.Value:0.##} for this nutrient, so the new amount is not clear.");

        List<string> notes = [];
        var rounded = Round(nutrient, value);
        if (rounded != value) notes.Add($"{value:0.##} is rounded to {rounded:0.##} for the label.");
        else if (nutrient == NoticeNutrient.Sodium && numbers.Count == 1) notes.Add("The notice gives one sodium amount. We assume it is also the amount before rounding.");
        if (product is null) notes.Add("Not compared with the current amount, because the product is not known yet.");
        else if (read.All(v => v.Old.Trim() == "")) notes.Add("The notice does not give the current amount, so it could not be compared.");
        return new(nutrient, rounded, nutrient == NoticeNutrient.Sodium ? value : null, quote, null, notes.Count > 0 ? string.Join(" ", notes) : null);
    }

    private static string? FindProblem(ReadValue v, NoticeText text, IReadOnlyList<decimal> current)
    {
        if (!text.Has(v.Quote)) return NotVerbatim;
        if (v.New.Trim() == "") return "The notice does not give the new amount.";
        if (NoticeText.Number(v.New) is not { } value) return $"\"{v.New}\" is not a clear number.";
        if (NoticeText.FindProblem(v.Quote, value, v.Nutrient) is { } problem) return problem;

        // 每份：要有原话，而且这句话没有写每 100 g。通知里别处写了每 100 g 时，这句话自己就要写明每份。
        var sentence = text.Around(v.Quote);
        if (NoticeText.SaysPer100(sentence) || v.Basis == NoticeBasis.Per100) return "The amount is per 100 g or 100 mL, not per serving.";
        if (v.Basis != NoticeBasis.PerServing || !text.Has(v.Stated) || !NoticeText.SaysServing(v.Stated) || NoticeText.SaysPer100(v.Stated)
            || (NoticeText.SaysPer100(text.Text) && !NoticeText.SaysServing(sentence)))
            return "The notice does not say that this amount is per serving.";

        if (v.Old.Trim() == "") return null;
        if (NoticeText.Number(v.Old) is not { } old) return $"\"{v.Old}\" is not a clear number.";
        if (NoticeText.FindProblem(v.Quote, old, v.Nutrient) is { } oldProblem) return oldProblem;
        return current.Count == 0 || current.Contains(old) ? null : $"The notice says the current amount is {old:0.##}, but our data says {current[0]:0.##}.";
    }

    private static decimal Round(NoticeNutrient nutrient, decimal value) => nutrient switch
    {
        NoticeNutrient.Sodium => NutritionFactsRounding.SodiumMilligrams(value),
        NoticeNutrient.Sugars => NutritionFactsRounding.SugarsGrams(value),
        NoticeNutrient.SaturatedFat or NoticeNutrient.TransFat => NutritionFactsRounding.SaturatedFatGrams(value),
        _ => value // 钙的取整规则还没有写
    };

    private static bool IsAboutAnother(string sentence, Product? product, IReadOnlyList<Product> products)
    {
        bool Names(Product p) => NoticeText.HasWords(sentence, p.Sku) || NoticeText.HasWords(sentence, p.Name.English) || NoticeText.HasWords(sentence, p.Name.French);
        return product is not null && !Names(product) && products.Any(p => p != product && Names(p));
    }

    // ---- 配料 ----

    private static (List<FormIngredient> Add, List<FormIngredient> Remove) ReadIngredients(
        NoticeText text, IReadOnlyList<ReadIngredient> read, Product? product, IReadOnlyList<Product> products, IReadOnlyList<Ingredient> available)
    {
        var items = product is null ? null : IngredientList.Split(product.Ingredients);
        List<FormIngredient> add = [], remove = [];
        foreach (var r in read)
        {
            var quote = NoticeText.Plain(r.Quote);
            FormIngredient Blank(string problem) => new(null, null, null, text.Has(quote) ? quote : "", problem);
            var both = read.Any(o => o.Action != r.Action && Key(o.Name) == Key(r.Name));
            var problem = !text.Has(quote) || !NoticeText.HasWords(quote, r.Name) ? NotVerbatim
                : both ? $"The notice both adds and removes \"{r.Name}\"."
                : AmountOf(r.Name).IsMatch(quote) ? $"Only the amount of \"{r.Name}\" seems to change." : null;

            if (r.Action == NoticeAction.Add)
            {
                var match = available.FirstOrDefault(i => Key(i.English) == Key(r.Name) || Key(i.French) == Key(r.Name));
                problem ??= match is null ? $"\"{r.Name}\" is not in the list of ingredients that can be added here."
                    : items is not null && items.Any(i => Head(i.English) == Key(match.English)) ? $"\"{r.Name}\" is already in the ingredient list." : null;
                add.Add(problem is null ? new(match!.Id, match.English, match.French, quote, null) : Blank(problem));
            }
            else
            {
                var matches = items?.Where(i => Head(i.English) == Key(r.Name) || Head(i.French) == Key(r.Name) || Key(i.English) == Key(r.Name) || Key(i.French) == Key(r.Name)).ToList();
                problem ??= product is null ? "Choose the product first."
                    : matches is null ? "The English and French ingredient lists do not have the same number of items."
                    : matches.Count != 1 ? $"\"{r.Name}\" is not one item of the current ingredient list." : null;
                remove.Add(problem is null ? new(matches![0].English, matches[0].English, matches[0].French, quote, null) : Blank(problem));
            }
        }

        // 通知里写了清单上的配料，模型却没有提到。
        foreach (var i in available.Where(i => items is null || !items.Any(x => Head(x.English) == Key(i.English))))
            if (!read.Any(r => NoticeText.HasWords(r.Name, i.English) || NoticeText.HasWords(r.Name, i.French) || Key(r.Name) == Key(i.English) || Key(r.Name) == Key(i.French))
                && text.Sentences.FirstOrDefault(s => (NoticeText.HasWords(s, i.English) || NoticeText.HasWords(s, i.French)) && !IsAboutAnother(s, product, products)) is { } sentence)
                add.Add(new(null, null, null, sentence, $"The notice mentions \"{i.English}\". Is it added?"));

        return (add.DistinctBy(a => a.Id ?? a.Quote + a.Problem).ToList(), remove.DistinctBy(a => a.Id ?? a.Quote + a.Problem).ToList());
    }

    /// <summary>"less salt"、"moins de sel"：只是用量变了，不是加或去掉。</summary>
    private static Regex AmountOf(string name) => new($@"(?i)\b(less|more|fewer|reduced|moins|plus|davantage)\s+(of\s+|the\s+|de\s+|d')*{Regex.Escape(NoticeText.Plain(name))}(?!\w)");

    /// <summary>括号前面的名称，"Butter (milk)" 是 butter。</summary>
    private static string Head(string item) => Key(item.Split('(')[0]);

    /// <summary>比较用：不管大小写、冠词和单复数。</summary>
    private static string Key(string name) =>
        string.Join(' ', Article().Replace(NoticeText.Plain(name).ToLowerInvariant(), "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length > 3 ? w.TrimEnd('s') : w));

    [GeneratedRegex(@"(?i)^(the |our |some |de la |de l'|des |du |les |le |la |l'|d'|nos |notre )")] private static partial Regex Article();
    /// <summary>只说明是哪一版的词，不是产品名。"spicy"、"light" 这类可能是另一个产品，不在这里。</summary>
    [GeneratedRegex(@"(?i)^((new|lighter|reformulated|improved|updated|revised|current|nouveau|nouvel|nouvelle)( |$))+|( (reformulé|amélioré|révisé)e?s?)+$")] private static partial Regex Version();
}
