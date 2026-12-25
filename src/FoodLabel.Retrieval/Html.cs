using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace FoodLabel.Retrieval;

/// <summary>HTML 的一个节点：Tag 是 "" 时是文字，否则是元素。</summary>
public sealed class HtmlNode(string tag, string text = "", string classes = "")
{
    public string Tag { get; } = tag;
    public string Text { get; } = text;
    public HtmlNode? Parent { get; private set; }
    public List<HtmlNode> Children { get; } = [];

    private readonly string[] _classes = classes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public bool HasClass(string name) => _classes.Contains(name);

    public void Add(HtmlNode child)
    {
        child.Parent = this;
        Children.Add(child);
    }

    /// <summary>自己和所有后代，按网页里的先后顺序。</summary>
    public IEnumerable<HtmlNode> All() => Children.SelectMany(c => c.All()).Prepend(this);

    public IEnumerable<HtmlNode> FollowingSiblings() =>
        Parent is null ? [] : Parent.Children.SkipWhile(c => c != this).Skip(1);
}

/// <summary>
/// 只为 docs/sources 里的网页写的简单解析器，不处理任意网页。
/// 解析得对不对由测试保证：每段文字都要能在原网页里逐字找到。
/// </summary>
public static partial class Html
{
    private static readonly HashSet<string> VoidTags =
        ["br", "img", "input", "meta", "link", "hr", "col", "area", "base", "source", "wbr"];

    private static readonly HashSet<string> BlockTags =
    [
        "p", "div", "li", "ul", "ol", "td", "th", "tr", "table", "thead", "tbody", "br", "h1", "h2", "h3", "h4", "h5", "h6",
        "dd", "dt", "dl", "caption", "section", "figure", "figcaption", "details", "aside"
    ];

    [GeneratedRegex("""<!--.*?-->|<(script|style)\b.*?</\1\s*>|<(?<close>/?)(?<tag>[a-zA-Z][a-zA-Z0-9]*)(?<attributes>(?:"[^"]*"|'[^']*'|[^'">])*)>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TagPattern();

    [GeneratedRegex("""\bclass\s*=\s*(?:"(?<c>[^"]*)"|'(?<c>[^']*)')""", RegexOptions.IgnoreCase)]
    private static partial Regex ClassPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static HtmlNode Parse(string html)
    {
        var root = new HtmlNode("root");
        var current = root;
        var position = 0;

        foreach (Match match in TagPattern().Matches(html))
        {
            AddText(html[position..match.Index]);
            position = match.Index + match.Length;

            var tag = match.Groups["tag"].Value.ToLowerInvariant();
            if (tag == "") continue; // 注释、脚本、样式

            if (match.Groups["close"].Value == "/")
            {
                // 找到最近的同名元素并关闭它；找不到就忽略多余的结束标签。
                var open = current;
                while (open is not null && open.Tag != tag) open = open.Parent;
                if (open?.Parent is not null) current = open.Parent;
                continue;
            }

            var node = new HtmlNode(tag, classes: ClassPattern().Match(match.Groups["attributes"].Value).Groups["c"].Value);
            current.Add(node);
            if (!VoidTags.Contains(tag)) current = node;
        }
        AddText(html[position..]);
        return root;

        void AddText(string text)
        {
            if (text != "") current.Add(new HtmlNode("", WebUtility.HtmlDecode(text)));
        }
    }

    public static bool IsBlock(HtmlNode node) => BlockTags.Contains(node.Tag);

    /// <summary>脚注标记，例如上标的 "Footnote 1"。它会插在句子中间，所以去掉。</summary>
    public static bool IsFootnoteMark(HtmlNode node) => node.Tag == "sup" && node.All().Any(n => n.HasClass("fn-lnk"));

    public static string PlainText(params IEnumerable<HtmlNode> nodes)
    {
        var text = new StringBuilder();
        foreach (var node in nodes) Append(node);
        return Whitespace().Replace(text.ToString(), " ").Trim();

        void Append(HtmlNode node)
        {
            if (IsFootnoteMark(node)) return;
            // 段落、单元格之间要有空格，行内标签（如 <em>）前后不能加。
            var block = IsBlock(node);
            if (block) text.Append(' ');
            text.Append(node.Text);
            foreach (var child in node.Children) Append(child);
            if (block) text.Append(' ');
        }
    }
}
