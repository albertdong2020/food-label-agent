using System.Text.RegularExpressions;

namespace FoodLabel.Retrieval;

/// <summary>一段还没分配编号的文字。Blocks 是不可再分的小块，按原文顺序，中间没有漏掉内容。</summary>
internal sealed record Section(string Reference, string Context, IReadOnlyList<string> Blocks);

/// <summary>把 docs/sources 里的网页切成段落。每种文件的结构不同，各有各的切法。</summary>
public static partial class PassageBuilder
{
    /// <param name="maxLength">一段最多多少个字符。一个小块本身更长时，不再切开。</param>
    public static IReadOnlyList<Passage> LoadFolder(string sourceFolder, int maxLength)
    {
        List<Passage> passages = [];
        foreach (var line in File.ReadLines(Path.Combine(sourceFolder, "manifest.csv")).Skip(1))
        {
            // 法规的网址里有逗号，所以那一栏带引号。
            var match = ManifestLine().Match(line);
            var file = match.Groups["file"].Value;
            var name = Path.GetFileNameWithoutExtension(file);
            var language = name.EndsWith("-fr") ? Language.French : Language.English;
            var document = name.EndsWith("-fr") ? name[..^3] : name;

            var main = Html.Parse(File.ReadAllText(Path.Combine(sourceFolder, file))).All().First(n => n.Tag == "main");
            var sections = document switch
            {
                "fop-guide" => GuideSections(main, "Guide"),
                "claims-table" => ItemTables(main, "Claims table, item "),
                "daily-values" => DailyValues(main),
                "reference-amounts" => [.. ItemTables(main, "Reference amounts, item "), .. Footnotes(main, "Reference amounts")],
                _ when document.StartsWith("fdr-") => LawSections(main),
                _ => throw new InvalidDataException($"不知道怎么切 {file}")
            };

            var number = 0;
            foreach (var section in sections)
            foreach (var (context, text) in Split(section, maxLength))
                passages.Add(new Passage($"{name}#{++number}", language, section.Reference, context, text, match.Groups["url"].Value, file));
        }
        return passages;
    }

    /// <summary>把小块拼成不超过 maxLength 的段落。拆成几段时，后面几段的上下文带上第一块（通常是引出列表的那句话）。</summary>
    private static IEnumerable<(string Context, string Text)> Split(Section section, int maxLength)
    {
        List<string> current = [];
        var first = true;
        foreach (var block in section.Blocks)
        {
            if (current.Count > 0 && current.Sum(b => b.Length + 1) + block.Length > maxLength)
            {
                yield return Finish();
                current = [];
                first = false;
            }
            current.Add(block);
        }
        if (current.Count > 0) yield return Finish();

        (string, string) Finish() =>
            (first ? section.Context : $"{section.Context} {section.Blocks[0]}".Trim(), string.Join(" ", current));
    }

    // ---------- 法规 ----------

    /// <summary>按"款"切，例如 B.01.350(2)。定义按词条切，表格按行切。</summary>
    private static List<Section> LawSections(HtmlNode main)
    {
        List<Section> sections = [];
        Dictionary<int, string> headings = [];
        var section = "";
        var reference = "";

        foreach (var node in main.All())
        {
            if (HeadingLevel(node) is { } level)
            {
                foreach (var deeper in headings.Keys.Where(k => k >= level).ToList()) headings.Remove(deeper);
                headings[level] = Html.PlainText(node);
            }
            else if (node.Tag == "p" && (node.HasClass("Subsection") || node.HasClass("Section")))
            {
                var label = node.All().FirstOrDefault(n => n.HasClass("sectionLabel"));
                if (label is not null) section = Html.PlainText(label);
                var number = node.All().FirstOrDefault(n => n.HasClass("lawlabel"));
                reference = $"FDR {section}{(number is null ? "" : Html.PlainText(number))}";

                // 一款包括它后面的 (a)、(b) 等，到下一款、定义、表格或修订历史为止。
                var parts = node.FollowingSiblings().TakeWhile(s => !s.All().Any(StartsSomethingElse)).Prepend(node);
                Add(reference, "", parts.SelectMany(Blocks).ToList());
            }
            else if (node.Tag == "dl" && node.HasClass("Definition"))
            {
                // <dl> 里依次是 <dt>词条</dt><dd>定义</dd>，每个词条一段。
                var term = "";
                foreach (var child in node.Children)
                {
                    if (child.Tag == "dt") term = Html.PlainText(child);
                    else if (child.Tag == "dd" && !IsRepealed(child)) Add($"{reference} \"{term}\"", "", Blocks(child).ToList());
                }
            }
            else if (node.Tag == "table")
            {
                foreach (var row in ItemRows(node))
                    Add($"FDR {section} table, item {row.Item}", TableContext(node), [row.Text]);
            }
        }
        return sections;

        void Add(string where, string context, List<string> blocks) =>
            sections.Add(new Section(where, $"{string.Join(" ", headings.OrderBy(h => h.Key).Select(h => h.Value))} {context}".Trim(), blocks));

        static bool IsRepealed(HtmlNode n) => RepealedNote().IsMatch(Html.PlainText(n));

        static bool StartsSomethingElse(HtmlNode n) =>
            n.Tag is "dl" or "table" or "figure" || HeadingLevel(n) is not null
            || n.HasClass("Subsection") || n.HasClass("Section") || n.HasClass("HistoricalNote") || n.HasClass("HistoricalNoteSubItem");
    }

    // ---------- 有编号的表格 ----------

    private static List<Section> ItemTables(HtmlNode main, string prefix) =>
        [.. from table in main.All().Where(n => n.Tag == "table")
            from row in ItemRows(table)
            select new Section(prefix + row.Item, TableContext(table), [row.Text])];

    private static List<Section> DailyValues(HtmlNode main) =>
        [.. main.All().Where(n => n.Tag == "table").SelectMany((table, i) =>
            ItemRows(table).Select(row => new Section($"Daily values, Part {i + 1}, item {row.Item}", TableContext(table), [row.Text])))];

    /// <summary>表格里一个编号的内容。有的编号占好几行（rowspan），要合在一起。</summary>
    private static List<(string Item, string Text)> ItemRows(HtmlNode table)
    {
        List<(string Item, List<HtmlNode> Rows)> items = [];
        foreach (var row in table.All().Where(n => n.Tag == "tr" && n.Parent!.Tag != "thead"))
        {
            var first = row.Children.FirstOrDefault(c => c.Tag is "td" or "th");
            var number = first is null ? "" : Html.PlainText(first).TrimEnd('.');
            if (ItemNumber().IsMatch(number)) items.Add((number, [row]));
            else if (items.Count > 0) items[^1].Rows.Add(row);
        }
        return items.Select(i => (i.Item, Html.PlainText(i.Rows))).ToList();
    }

    /// <summary>表格的标题和表头；没有标题时，用它前面最近的小标题。</summary>
    private static string TableContext(HtmlNode table)
    {
        var caption = table.Children.FirstOrDefault(c => c.Tag == "caption")
            ?? table.Parent!.All().FirstOrDefault(n => n.HasClass("tableTitle"))
            ?? table.Parent!.Children.TakeWhile(c => c != table).LastOrDefault(c => HeadingLevel(c) is not null);
        return Html.PlainText(table.Children.Where(c => c.Tag == "thead").Prepend(caption ?? new HtmlNode("")));
    }

    private static List<Section> Footnotes(HtmlNode main, string document)
    {
        List<Section> notes = [];
        foreach (var aside in main.All().Where(n => n.Tag == "aside"))
        foreach (var note in aside.All().Where(n => n.Tag == "dd"))
        {
            // 最后一段是"返回脚注"的链接，不是内容。
            var blocks = note.Children.Where(c => !c.HasClass("fn-rtn")).SelectMany(Blocks).ToList();
            notes.Add(new Section($"{document}, footnote {notes.Count + 1}", "", blocks));
        }
        return notes;
    }

    // ---------- 指南 ----------

    /// <summary>按最小的小节切，例如 4.3。</summary>
    private static List<Section> GuideSections(HtmlNode main, string document)
    {
        List<Section> sections = [];
        Dictionary<int, string> headings = [];
        List<string> blocks = [];
        var reference = "";
        var appendix = "";
        var numberedLevel = 0;

        Walk(main);
        Flush();
        return sections;

        void Walk(HtmlNode node)
        {
            if (node.HasClass("pagedetails") || node.Tag is "nav") return;
            // 图片的文字说明不收。它把前后的文字隔开了，所以要另起一段，免得拼出原文里没有的句子。
            if (node.Tag is "details" or "img") { Flush(); return; }

            if (HeadingLevel(node) is { } level)
            {
                Flush();
                var title = Html.PlainText(node);
                foreach (var deeper in headings.Keys.Where(k => k >= level).ToList()) headings.Remove(deeper);
                headings[level] = title;

                // 小节里没有编号的小标题：内容仍属于这个小节。
                if (reference != "" && level > numberedLevel && !IsNumbered(title)) return;

                numberedLevel = level;
                if (SectionNumber().Match(title) is { Success: true } number) (reference, appendix) = ($"{document} {number.Groups[1].Value}", "");
                else if (AppendixNumber().Match(title) is { Success: true } a) reference = appendix = $"{document} Appendix {a.Groups[1].Value}";
                else if (appendix != "" && ExampleLetter().Match(title) is { Success: true } e) reference = $"{appendix}, Example {e.Groups[1].Value}";
                else reference = ""; // 目录之类，不收
            }
            else if (node.Tag == "table") blocks.Add(Html.PlainText(node));
            else if (node.Children.Any(c => c.All().Any(IsStructure))) WalkMixed(node);
            else if (Html.PlainText(node) is { Length: > 0 } text) blocks.Add(text);
        }

        // 例如 <li>一句话 <ul>...</ul></li>：先收前面的文字，再进到里面的列表。
        void WalkMixed(HtmlNode node)
        {
            foreach (var group in GroupInline(node, IsStructure))
            {
                if (group is [var single] && single.All().Any(IsStructure)) Walk(single);
                else if (Html.PlainText(group) is { Length: > 0 } text) blocks.Add(text);
            }
        }

        void Flush()
        {
            if (blocks.Count > 0 && reference != "")
                sections.Add(new Section(reference, string.Join(" ", headings.OrderBy(h => h.Key).Select(h => h.Value)), blocks));
            blocks = [];
        }

        static bool IsNumbered(string title) =>
            SectionNumber().IsMatch(title) || AppendixNumber().IsMatch(title) || ExampleLetter().IsMatch(title);

        static bool IsStructure(HtmlNode n) => Html.IsBlock(n) && n.Tag != "br" || n.Tag is "img" or "nav";
    }

    // ---------- 共用 ----------

    /// <summary>把一个元素拆成不可再分的小块：段落、列表项、单元格里的文字。</summary>
    private static IEnumerable<string> Blocks(HtmlNode node)
    {
        if (!node.Children.Any(c => c.All().Any(IsBlock)))
        {
            if (Html.PlainText(node) is { Length: > 0 } text) yield return text;
            yield break;
        }
        foreach (var group in GroupInline(node, IsBlock))
        {
            if (group is [var single] && single.All().Any(IsBlock))
                foreach (var inner in Blocks(single)) yield return inner;
            else if (Html.PlainText(group) is { Length: > 0 } text) yield return text;
        }

        static bool IsBlock(HtmlNode n) => Html.IsBlock(n) && n.Tag != "br";
    }

    /// <summary>把子节点分组：连续的行内内容合成一组，含有块级元素的各自一组。</summary>
    private static IEnumerable<List<HtmlNode>> GroupInline(HtmlNode node, Func<HtmlNode, bool> isBlock)
    {
        List<HtmlNode> inline = [];
        foreach (var child in node.Children)
        {
            if (!child.All().Any(isBlock)) { inline.Add(child); continue; }
            if (inline.Count > 0) yield return inline;
            inline = [];
            yield return [child];
        }
        if (inline.Count > 0) yield return inline;
    }

    private static int? HeadingLevel(HtmlNode node) =>
        node.Tag is ['h', >= '1' and <= '6' and var level] ? level - '0' : null;

    // 已废止的词条只剩一句 "[Repealed, SOR/...]"。
    [GeneratedRegex(@"\[(?:Repealed|Abrogée?s?), (?:SOR|DORS)/")]
    private static partial Regex RepealedNote();

    [GeneratedRegex("""^(?<file>[^,]+),(?:"(?<url>[^"]+)"|(?<url>[^,]+)),""")]
    private static partial Regex ManifestLine();

    [GeneratedRegex(@"^(?:[A-Z]\.)?\d+(?:\.\d+)*$")]
    private static partial Regex ItemNumber();

    [GeneratedRegex(@"^(\d+(?:\.\d+)*)\.?\s")]
    private static partial Regex SectionNumber();

    [GeneratedRegex(@"^(?:Appendix|Annexe)\s(\d+)")]
    private static partial Regex AppendixNumber();

    [GeneratedRegex(@"^(?:Example|Exemple)\s([A-Z])\b")]
    private static partial Regex ExampleLetter();
}
