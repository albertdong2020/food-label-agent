using System.Text.RegularExpressions;

namespace FoodLabel.Rules;

/// <summary>B.01.010.1(1) 列出的过敏原和麸质来源。</summary>
public enum AllergenSource
{
    Almonds, BrazilNuts, Cashews, Hazelnuts, MacadamiaNuts, Pecans, PineNuts, Pistachios, Walnuts,
    Peanuts, Sesame, Wheat, Triticale, Eggs, Milk, Soy, Crustaceans, Molluscs, Fish, Mustard,
    Barley, Oats, Rye
}

/// <param name="ShownInEnglish">英语标签上有没有写明来源；null 表示代码不能判断。</param>
/// <param name="EnglishName">声明里可以用的官方名称。</param>
public sealed record AllergenCheck(
    AllergenSource Source, bool? ShownInEnglish, bool? ShownInFrench, string EnglishName, string FrenchName, IReadOnlyList<Citation> Citations);

/// <summary>
/// 已知产品含有某种过敏原时，检查标签有没有写明来源：配料表或声明，有一处就行（B.01.010.1(2)）。
/// 产品含不含过敏原由调用的人提供，这里不猜。
/// </summary>
public static class AllergenSources
{
    // B.01.010.1(6)、(7) 规定的名称，来自英语和法语原文。第一个用来写进声明。
    private static readonly Dictionary<AllergenSource, (string[] English, string[] French)> Names = new()
    {
        [AllergenSource.Almonds] = (["Almonds", "Almond"], ["Amandes", "Amande"]),
        [AllergenSource.BrazilNuts] = (["Brazil nuts", "Brazil nut"], ["Noix du Brésil"]),
        [AllergenSource.Cashews] = (["Cashews", "Cashew"], ["Noix de cajou"]),
        [AllergenSource.Hazelnuts] = (["Hazelnuts", "Hazelnut"], ["Noisettes", "Noisette"]),
        [AllergenSource.MacadamiaNuts] = (["Macadamia nuts", "Macadamia nut"], ["Noix de macadamia"]),
        [AllergenSource.Pecans] = (["Pecans", "Pecan"], ["Pacanes", "Pacane"]),
        [AllergenSource.PineNuts] = (["Pine nuts", "Pine nut"], ["Pignons", "Pignon"]),
        [AllergenSource.Pistachios] = (["Pistachios", "Pistachio"], ["Pistaches", "Pistache"]),
        [AllergenSource.Walnuts] = (["Walnuts", "Walnut"], ["Noix"]),
        [AllergenSource.Peanuts] = (["Peanuts", "Peanut"], ["Arachides", "Arachide"]),
        [AllergenSource.Sesame] = (["Sesame", "Sesame seed", "Sesame seeds"], ["Sésame"]),
        [AllergenSource.Wheat] = (["Wheat"], ["Blé"]),
        [AllergenSource.Triticale] = (["Triticale"], ["Triticale"]),
        [AllergenSource.Eggs] = (["Eggs", "Egg"], ["Œufs", "Œuf", "Oeufs", "Oeuf"]),
        [AllergenSource.Milk] = (["Milk"], ["Lait"]),
        [AllergenSource.Soy] = (["Soy", "Soya", "Soybean", "Soybeans"], ["Soja", "Soya"]),
        [AllergenSource.Mustard] = (["Mustard", "Mustard seed", "Mustard seeds"], ["Moutarde"]),
        [AllergenSource.Barley] = (["Barley"], ["Orge"]),
        [AllergenSource.Oats] = (["Oats"], ["Avoine"]),
        [AllergenSource.Rye] = (["Rye"], ["Seigle"])
        // 甲壳类、软体类和鱼要写具体的通用名称，例如 shrimp，名单在另一份官方文件里，所以交给人。
    };

    public static AllergenCheck Check(AllergenSource source, IReadOnlyList<string> english, IReadOnlyList<string> french) =>
        Names.TryGetValue(source, out var names)
            ? new(source, IsShown(names.English, english), IsShown(names.French, french), names.English[0], names.French[0], [Citations.AllergenSource])
            : new(source, null, null, "", "", [Citations.AllergenSource]);

    // 椰奶不是牛奶，先去掉，免得把 "coconut milk" 当成已写明牛奶。法语的坚果名称里有 noix，单独的 Noix 是核桃。
    private static bool IsShown(string[] names, IReadOnlyList<string> texts) => texts
        .Select(t => Regex.Replace(t, "coconut milk|lait de coco" + (names is ["Noix"] ? "|noix (du brésil|de cajou|de macadamia|de coco|de muscade)" : ""), "", RegexOptions.IgnoreCase))
        .Any(t => names.Any(n => Regex.IsMatch(t, $@"(?<!\w){Regex.Escape(n)}(?!\w)", RegexOptions.IgnoreCase)));
}
