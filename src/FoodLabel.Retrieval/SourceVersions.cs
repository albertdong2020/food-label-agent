using System.Text.RegularExpressions;

namespace FoodLabel.Retrieval;

/// <summary>一条引用背后的官方编号和日期。都照原文的写法，不换算；原文没写的就是 null，不猜。</summary>
/// <param name="Number">法规编号，例如 C.R.C., c. 870；指南写 Version 2。</param>
/// <param name="LastAmended">整部法规最近修订的日期，不是这一条的生效日期。</param>
/// <param name="CurrentTo">法规网页的内容更新到哪一天。</param>
/// <param name="PageModified">正文没写版本日期时，网页写明的修改日期。</param>
/// <param name="Amendments">这一条的修订记录（SOR 编号）。空的表示不是法规，或者已存的网页里没有。</param>
public sealed record SourceVersion(
    string Reference, string Document, string? Number, string? Published, string? Supersedes,
    string? LastAmended, string? CurrentTo, string? PageModified, IReadOnlyList<string> Amendments)
{
    /// <summary>给人看的一行。</summary>
    public string Summary => string.Join("; ", new[]
    {
        Number is null ? Document : $"{Document}, {Number}",
        Label("published", Published), Label("supersedes", Supersedes), Label("last amended", LastAmended), Label("current to", CurrentTo),
        Label("page modified", PageModified), Label("section history", Amendments.Count == 0 ? null : string.Join(" / ", Amendments))
    }.OfType<string>());

    private static string? Label(string name, string? value) => value is null ? null : $"{name} {value}";
}

/// <summary>从 docs/sources 的英语网页里读出官方编号和日期。第一次用到时才读。</summary>
public sealed partial class SourceVersions(string folder)
{
    private readonly Lazy<Dictionary<string, SourceVersion>> _documents = new(() => LoadDocuments(folder));
    private readonly Lazy<ILookup<string, string>> _amendments = new(() => LoadAmendments(folder));

    /// <summary>认得规则引用和检索段落的两种写法，例如 "FOP guide, 4.2" 和 "Guide 4.2"。不认识就返回 null。</summary>
    public SourceVersion? Find(string reference)
    {
        var file = reference switch
        {
            _ when reference.StartsWith("FDR ") => "fdr",
            _ when reference.StartsWith("FOP guide") || reference.StartsWith("Guide ") => "fop-guide",
            _ when reference.StartsWith("Table of Daily Values") || reference.StartsWith("Daily values") => "daily-values",
            _ when reference.StartsWith("Table of Permitted") || reference.StartsWith("Claims table") => "claims-table",
            _ when reference.StartsWith("Reference amounts") => "reference-amounts",
            _ => null
        };
        if (file is null) return null;
        return _documents.Value[file] with { Reference = reference, Amendments = _amendments.Value[SectionNumber().Match(reference).Value].Distinct().ToList() };
    }

    private static Dictionary<string, SourceVersion> LoadDocuments(string folder)
    {
        // 法规分成几个网页下载，日期必须相同，否则引用的就不是同一个版本。
        var law = Directory.GetFiles(folder, "fdr-*.html").Where(f => !f.EndsWith("-fr.html"))
            .Select(f => LawDates().Match(Text(f))).Select(m => (Current: Required(m, "current"), Amended: Required(m, "amended"))).Distinct().Single();

        var guide = Text(Path.Combine(folder, "fop-guide.html"));
        var claims = Path.Combine(folder, "claims-table.html");
        var amounts = Text(Path.Combine(folder, "reference-amounts.html"));
        SourceVersion Document(string name) => new("", name, null, null, null, null, null, null, []);

        return new()
        {
            ["fdr"] = Document("Food and Drug Regulations") with { Number = "C.R.C., c. 870", CurrentTo = law.Current, LastAmended = law.Amended },
            ["fop-guide"] = Document("Front-of-package nutrition symbol labelling guide for industry") with
            {
                Number = Required(GuideVersion().Match(guide), "number"),
                Published = Required(GuideVersion().Match(guide), "date"),
                PageModified = Modified(Path.Combine(folder, "fop-guide.html"))
            },
            ["daily-values"] = Document("Table of Daily Values") with
            {
                Published = Required(PublishedOn().Match(Text(Path.Combine(folder, "daily-values.html"))), "date")
            },
            ["reference-amounts"] = Document("Table of Reference Amounts for Food") with
            {
                Published = Required(PublishedOn().Match(amounts), "date"),
                Supersedes = Required(SupersedesDate().Match(amounts), "date")
            },
            // 正文里没有版本日期，只能用网页自己写的修改日期。
            ["claims-table"] = Document("Table of Permitted Nutrient Content Statements and Claims") with { PageModified = Modified(claims) }
        };
    }

    private static ILookup<string, string> LoadAmendments(string folder)
    {
        List<(string Section, string Amendment)> found = [];
        foreach (var file in Directory.GetFiles(folder, "fdr-*.html").Where(f => !f.EndsWith("-fr.html")).Order(StringComparer.Ordinal))
        {
            var section = "";
            foreach (var node in Html.Parse(File.ReadAllText(file)).All().First(n => n.Tag == "main").All())
            {
                if (node.HasClass("sectionLabel")) section = Html.PlainText(node);
                else if (node.HasClass("HistoricalNoteSubItem")) found.Add((section, Html.PlainText(node)));
            }
        }
        return found.ToLookup(f => f.Section, f => f.Amendment);
    }

    private static string Text(string file) => Html.PlainText(Html.Parse(File.ReadAllText(file)));

    private static string Modified(string file) => Required(ModifiedMeta().Match(File.ReadAllText(file)), "date");

    /// <summary>重新下载以后网页格式变了，就要报错，不能悄悄少一个日期。</summary>
    private static string Required(Match match, string group) =>
        match.Success ? match.Groups[group].Value : throw new InvalidDataException($"官方网页里找不到 {group}，格式可能变了");

    [GeneratedRegex(@"Regulations are current to (?<current>\d{4}-\d{2}-\d{2}) and last amended on (?<amended>\d{4}-\d{2}-\d{2})")]
    private static partial Regex LawDates();

    [GeneratedRegex(@"(?<number>Version \d+)\b.{0,200}?Date published: (?<date>[A-Z][a-z]+ \d{4})")]
    private static partial Regex GuideVersion();

    [GeneratedRegex(@"Published on: (?<date>(?:[A-Z][a-z]+ \d{1,2}|\d{1,2} [A-Z][a-z]+), \d{4})")]
    private static partial Regex PublishedOn();

    [GeneratedRegex(@"Supersedes: (?<date>[A-Z][a-z]+ \d{1,2}, \d{4})")]
    private static partial Regex SupersedesDate();

    [GeneratedRegex("""<meta name="dcterms\.modified"[^>]*content="(?<date>\d{4}-\d{2}-\d{2})""")]
    private static partial Regex ModifiedMeta();

    [GeneratedRegex(@"(?<=^FDR )[A-Z]\.\d{2}\.\d{3}(?:\.\d+)?")]
    private static partial Regex SectionNumber();
}
