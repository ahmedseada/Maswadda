using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements;

/// <summary>
/// The content of a web page as Markdown, in the page's order: headings, paragraphs, lists, tables, code, quotes, pictures
/// with their captions and links. Menus, forms, hidden parts and the like are left out. Plain rules over the page's HTML;
/// never throws on broken HTML.
/// </summary>
public static partial class WebPageReader
{
    /// <summary>A longer page is cut there, and says so.</summary>
    public const int MaxCharacters = 60_000;

    /// <summary>Deeper elements are read as if they were on this level, so that no page can use up the stack.</summary>
    private const int MaxDepth = 150;

    private static readonly HashSet<string> Void = Set("area base br col embed hr img input link meta param source track wbr");

    /// <summary>Elements whose inside is not HTML, or not for reading.</summary>
    private static readonly HashSet<string> Raw = Set("script style textarea title noscript iframe template xmp noembed noframes");

    private static readonly HashSet<string> Junk =
        Set("script style textarea noscript iframe template head nav svg button input select option object embed canvas video audio dialog link meta");

    private static readonly HashSet<string> Block = Set(
        "address article aside blockquote body center dd details dialog div dl dt fieldset figcaption figure footer form h1 h2 h3 h4 h5 h6 header hr html legend li main " +
        "ol p pre section summary table tbody td tfoot th thead tr ul");

    private static readonly HashSet<string> JunkRoles = Set("navigation banner contentinfo search dialog alertdialog complementary menu menubar tablist toolbar");

    /// <summary>The page's content as Markdown, or an empty text when it has none (such as a page that scripts build).</summary>
    public static string ToMarkdown(string? html, Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        Node root = Parse(html ?? string.Empty);
        Uri baseUri = root.All("base").Select(b => LinkPageParser.Resolve(b.Get("href"), page)).FirstOrDefault(b => b is not null) is { } own ? new Uri(own) : page;
        Node content = MainPart(root);
        return new Writer(baseUri, page, content).Write();
    }

    private static HashSet<string> Set(string names) => [.. names.Split(' ')];

    // ---------------------------------------------------------------- which part to read

    private static Node MainPart(Node root)
    {
        Node body = root.All("body").FirstOrDefault() ?? root;
        List<Node> articles = [.. body.All("article")];
        Node? main = body.All().Where(n => n.Tag == "main" || n.Get("role") == "main").MaxBy(n => n.Length);
        if (main is not null && main.Length * 5 >= body.Length)
        {
            return main;
        }

        return articles.MaxBy(n => n.Length) is { } article && article.Length * 2 >= body.Length ? article : body;
    }

    // ---------------------------------------------------------------- HTML to a tree

    private sealed class Node(string tag, string source = "")
    {
        private Dictionary<string, string>? _attributes;

        public string Tag { get; } = tag;

        public string Text { get; init; } = string.Empty;

        public List<Node> Children { get; } = [];

        /// <summary>Characters of text inside, spaces not counted.</summary>
        public int Length { get; set; }

        public bool IsText => Tag.Length == 0;

        public string? Get(string name) =>
            (_attributes ??= LinkPageParser.Attributes(source)).TryGetValue(name, out string? value) ? WebUtility.HtmlDecode(value) : null;

        public bool IsHidden => HiddenPattern().IsMatch(QuotedPattern().Replace(source, string.Empty)) || Get("aria-hidden") == "true" || (Get("style") is { } style && HiddenStylePattern().IsMatch(style));

        public IEnumerable<Node> All(string? tag = null) =>
            Children.SelectMany(c => (c.IsText || (tag is not null && c.Tag != tag) ? [] : new[] { c }).Concat(c.All(tag)));
    }

    private static Node Parse(string html)
    {
        var root = new Node("html");
        var open = new List<Node> { root };
        int at = 0;
        while (at < html.Length)
        {
            int tag = html.IndexOf('<', at);
            if (tag < 0 || tag == html.Length - 1)
            {
                AddText(html[at..]);
                break;
            }

            if (html.AsSpan(tag).StartsWith("<!--"))
            {
                AddText(html[at..tag]);
                int close = html.IndexOf("-->", tag + 4, StringComparison.Ordinal);
                at = close < 0 ? html.Length : close + 3;
                continue;
            }

            char next = html[tag + 1];
            if (!char.IsAsciiLetter(next) && next is not ('/' or '!' or '?'))
            {
                AddText(html[at..(tag + 1)]); // a lone "<" is text
                at = tag + 1;
                continue;
            }

            AddText(html[at..tag]);
            int end = EndOfTag(html, tag + 1);
            string source = html[tag..end];
            at = end;
            if (next is '!' or '?')
            {
                continue;
            }

            string name = NamePattern().Match(source, next == '/' ? 2 : 1).Value.ToLowerInvariant();
            if (next == '/')
            {
                Close(name);
                continue;
            }

            MakeRoomFor(name);
            var node = new Node(name, source);
            open[^1].Children.Add(node);
            if (Raw.Contains(name))
            {
                int close = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                at = close < 0 ? html.Length : EndOfTag(html, close + 1);
            }
            else if (!Void.Contains(name) && !source.EndsWith("/>", StringComparison.Ordinal) && open.Count < MaxDepth)
            {
                open.Add(node);
            }
        }

        Measure(root);
        return root;

        void AddText(string text)
        {
            if (text.Length > 0)
            {
                string decoded = WebUtility.HtmlDecode(text);
                open[^1].Children.Add(new Node(string.Empty) { Text = decoded, Length = decoded.Count(c => !char.IsWhiteSpace(c)) });
            }
        }

        void Close(string name)
        {
            for (int i = open.Count - 1; i > 0; i--)
            {
                if (open[i].Tag == name)
                {
                    open.RemoveRange(i, open.Count - i);
                    return;
                }

                if (open[i].Tag is "td" or "th" or "table" && name is not ("table" or "tr" or "tbody" or "thead" or "tfoot"))
                {
                    return; // a stray end tag does not leave its cell
                }
            }
        }

        // End tags that HTML lets people leave out.
        void MakeRoomFor(string name)
        {
            (string[] ends, string[] within) = name switch
            {
                "li" => (["li"], ["ul", "ol"]),
                "dt" or "dd" => (["dt", "dd"], ["dl"]),
                "tr" => (["tr"], ["table"]),
                "td" or "th" => (["td", "th"], ["tr", "table"]),
                "tbody" or "tfoot" or "thead" => (["tbody", "thead", "tfoot"], ["table"]),
                "option" => (["option"], ["select"]),
                _ when Block.Contains(name) => (new[] { "p" }, new[] { "td", "th", "li", "table", "div", "section", "article", "button" }),
                _ => ([], Array.Empty<string>())
            };
            for (int i = open.Count - 1; ends.Length > 0 && i > 0 && !within.Contains(open[i].Tag); i--)
            {
                if (ends.Contains(open[i].Tag))
                {
                    open.RemoveRange(i, open.Count - i);
                    return;
                }
            }
        }
    }

    private static int EndOfTag(string html, int at)
    {
        char quote = '\0';
        for (; at < html.Length; at++)
        {
            char c = html[at];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'' && html[at - 1] is '=' or ' ')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return at + 1;
            }
        }

        return html.Length;
    }

    private static int Measure(Node node) => node.IsText ? node.Length : node.Length = Junk.Contains(node.Tag) ? 0 : node.Children.Sum(Measure);

    // ---------------------------------------------------------------- the tree to Markdown

    private sealed class Writer(Uri baseUri, Uri page, Node root)
    {
        /// <summary>Where a line ends inside a paragraph; no text has it, as every other space is one blank by then.</summary>
        private const string LineBreak = "\v";

        private int _left = MaxCharacters;

        public string Write()
        {
            List<string> blocks = Blocks(root.Children);
            int title = blocks.FindIndex(b => b.StartsWith("# ", StringComparison.Ordinal));
            if (title is > 0 and < 6 && blocks.Take(title).Sum(b => b.Length) < 500)
            {
                blocks.RemoveRange(0, title); // "Edit", "Share" and where the page is in its site
            }

            string text = string.Join("\n\n", blocks).Trim();
            return _left > 0 ? text : $"{text}\n\n*This page goes on. Page shows all of it.*";
        }

        private bool IsLeftOut(Node node) =>
            !node.IsText &&
            (Junk.Contains(node.Tag) || node.IsHidden || JunkRoles.Contains(node.Get("role") ?? string.Empty) ||
             (node.Tag == "header" && root.Tag is not ("main" or "article")) ||
             node.Tag == "footer" || (node.Tag == "sup" && ReferencePattern().IsMatch(node.Get("class") ?? string.Empty)) ||
             (node.Tag == "aside" && !NotePattern().IsMatch(node.Get("class") ?? string.Empty)) ||
             // A name such as "menu-open" on a box around most of the page says nothing about what is in it.
             (JunkNamePattern().IsMatch($"{node.Get("class")} {node.Get("id")}") && node.Length * 5 < root.Length * 2));

        private List<string> Blocks(IEnumerable<Node> nodes)
        {
            var blocks = new List<string>();
            var line = new StringBuilder();
            Add(nodes);
            Flush();
            return blocks;

            void Add(IEnumerable<Node> children)
            {
                foreach (Node node in children)
                {
                    if (_left <= 0)
                    {
                        return;
                    }

                    if (IsLeftOut(node))
                    {
                        continue;
                    }

                    if (!node.IsText && Block.Contains(node.Tag))
                    {
                        Flush();
                        blocks.AddRange(BlockOf(node).Where(b => b.Length > 0));
                    }
                    else if (!node.IsText && node.Tag != "a" && node.All().Any(n => Block.Contains(n.Tag)))
                    {
                        Add(node.Children); // a span around paragraphs
                    }
                    else
                    {
                        line.Append(Inline(node, isInTable: false));
                    }
                }
            }

            void Flush()
            {
                string text = Tidy(line.ToString());
                line.Clear();
                if (text.Length > 0)
                {
                    text = LineStartPattern().Replace(text.Replace(LineBreak, "\\\n", StringComparison.Ordinal), m => m.Groups["n"].Value + "\\" + m.Groups["mark"].Value);
                    _left -= text.Length;
                    blocks.Add(text);
                }
            }
        }

        private IEnumerable<string> BlockOf(Node node)
        {
            switch (node.Tag)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    string heading = Line(node);
                    _left -= heading.Length;
                    return [heading.Length == 0 ? string.Empty : $"{new string('#', node.Tag[1] - '0')} {heading}"];
                case "ul" or "ol":
                    return [List(node)];
                case "pre":
                    return [Code(node)];
                case "blockquote":
                    return [Prefixed(string.Join("\n\n", Blocks(node.Children)), "> ", "> ")];
                case "table":
                    return Table(node);
                case "hr":
                    return ["---"];
                case "figcaption":
                    return [Around("*", Line(node))];
                case "dt" or "summary" or "legend":
                    return [Around("**", Line(node))];
                default:
                    return Blocks(node.Children);
            }
        }

        private string List(Node list)
        {
            var text = new StringBuilder();
            int number = int.TryParse(list.Get("start"), out int start) && start >= 0 ? start : 1;
            foreach (Node child in list.Children.Where(c => !c.IsText && !IsLeftOut(c)))
            {
                string item = string.Empty;
                foreach (string block in Blocks(child.Tag == "li" ? child.Children : [child]))
                {
                    // A list inside the item follows its line; a blank line between them would push the lines apart.
                    item += (item.Length == 0 ? string.Empty : ListStartPattern().IsMatch(block) ? "\n" : "\n\n") + block;
                }

                if (item.Length > 0)
                {
                    string mark = list.Tag == "ol" ? $"{number++}. " : "- ";
                    text.Append(text.Length == 0 ? string.Empty : "\n").Append(Prefixed(item, mark, new string(' ', mark.Length)));
                }
            }

            return text.ToString();
        }

        private string Code(Node pre)
        {
            var text = new StringBuilder();
            Append(pre);
            string code = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n');
            if (string.IsNullOrWhiteSpace(code))
            {
                return string.Empty;
            }

            code = code.Length > Math.Max(0, _left) ? code[..Math.Max(0, _left)] : code;
            _left -= code.Length;
            Match language = LanguagePattern().Match(string.Join(' ', new[] { pre }.Concat(pre.All("code")).Select(n => n.Get("class"))));
            return MarkdownBlocks.Fence(code, language.Success ? language.Groups[1].Value : null);

            void Append(Node node)
            {
                text.Append(node.Tag == "br" ? "\n" : node.Text);
                node.Children.Where(c => c.IsText || !(Junk.Contains(c.Tag) || c.IsHidden)).ToList().ForEach(Append);
            }
        }

        private IEnumerable<string> Table(Node table)
        {
            List<Node> rows = [.. RowsOf(table)];
            bool isForLayout = rows.Count == 0 || rows.Max(r => r.Children.Count(c => c.Tag is "td" or "th")) < 2 ||
                rows.SelectMany(r => r.Children).Any(c => c.All().Any(n => n.Tag is "table" or "pre" or "h1" or "h2" or "h3"));
            if (isForLayout)
            {
                return rows.SelectMany(r => r.Children).Where(c => !c.IsText && !IsLeftOut(c)).SelectMany(c => Blocks(c.Children));
            }

            int columns = rows.Max(r => r.Children.Where(c => c.Tag is "td" or "th").Sum(c => Span(c, "colspan")));
            var blocks = new List<string> { table.Children.FirstOrDefault(c => c.Tag == "caption") is { } said ? Around("*", Line(said)) : string.Empty };
            bool hasHead = false;
            var lines = new List<List<string>>();
            var filled = new Dictionary<int, int>(); // column -> rows below that a taller cell also covers
            foreach (Node row in rows.TakeWhile(_ => _left > 0))
            {
                List<Node> own = [.. row.Children.Where(c => c.Tag is "td" or "th" && !IsLeftOut(c))];
                if (own is [var only] && Span(only, "colspan") >= columns && columns > 1)
                {
                    // One cell across the whole table is a heading or a picture between two parts of it.
                    AddRows();
                    blocks.AddRange(only.Tag == "th" ? [Around("**", Line(only))] : Blocks(only.Children));
                    continue;
                }

                hasHead |= lines.Count == 0 && own.Count > 0 && own.All(c => c.Tag == "th");
                var cells = new List<string>();
                foreach (Node cell in own)
                {
                    SkipFilled(cells);
                    string text = Cell(cell);
                    _left -= text.Length;
                    int wide = Span(cell, "colspan"), tall = Span(cell, "rowspan");
                    for (int i = 0; i < wide; i++)
                    {
                        if (tall > 1)
                        {
                            filled[cells.Count] = tall; // this row takes one off below
                        }

                        cells.Add(i == 0 ? text : string.Empty);
                    }
                }

                SkipFilled(cells);
                foreach (int column in filled.Keys.ToList())
                {
                    filled[column]--;
                }

                if (cells.Any(c => c.Length > 0))
                {
                    lines.Add(cells);
                }
            }

            AddRows();
            return blocks;

            void AddRows()
            {
                if (lines.Count > 0)
                {
                    blocks.Add(Rows(hasHead ? lines : [[], .. lines]));
                }

                lines.Clear();
                filled.Clear();
                hasHead = false;
            }

            void SkipFilled(List<string> cells)
            {
                while (filled.TryGetValue(cells.Count, out int left) && left > 0 && cells.Count < 40)
                {
                    cells.Add(string.Empty);
                }
            }
        }

        private static string Rows(List<List<string>> lines)
        {
            int columns = lines.Max(l => l.Count);
            var text = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                text.Append(i == 0 ? "|" : "\n|").AppendJoin('|', Enumerable.Range(0, columns).Select(c => $" {lines[i].ElementAtOrDefault(c)} ")).Append('|');
                if (i == 0)
                {
                    text.Append("\n|").Insert(text.Length, "---|", columns);
                }
            }

            return text.ToString();
        }

        private static IEnumerable<Node> RowsOf(Node table) => table.Children.SelectMany(c => c.Tag switch
        {
            "tr" => [c],
            "tbody" or "thead" or "tfoot" => c.Children.Where(r => r.Tag == "tr"),
            _ => []
        });

        private static int Span(Node cell, string name) => int.TryParse(cell.Get(name), out int span) ? Math.Clamp(span, 1, 40) : 1;

        /// <summary>All of a node in one line.</summary>
        private string Line(Node node) => Tidy(Inside(node, isInTable: true));

        private string Cell(Node cell) => Line(cell).Trim('·', ' ');

        private string Inside(Node node, bool isInTable) => string.Concat(node.Children.Where(c => !IsLeftOut(c)).Select(c => Inline(c, isInTable)));

        private string Inline(Node node, bool isInTable)
        {
            if (node.IsText)
            {
                return Escaped(SpacePattern().Replace(node.Text, " "));
            }

            switch (node.Tag)
            {
                case "br":
                    return isInTable ? " " : LineBreak;
                case "strong" or "b":
                    return Around("**", Inside(node, isInTable));
                case "em" or "i" or "cite" or "dfn" or "var":
                    return Around("*", Inside(node, isInTable));
                case "del" or "s" or "strike":
                    return Around("~~", Inside(node, isInTable));
                case "code" or "kbd" or "samp" or "tt":
                    string code = SpacePattern().Replace(PlainOf(node), " ").Trim();
                    return code.Length == 0 ? string.Empty : MarkdownBlocks.InlineCode(isInTable ? code.Replace("|", "\\|", StringComparison.Ordinal) : code);
                case "q":
                    return $"“{Inside(node, isInTable)}”";
                case "sup":
                    return Raised(node, "⁰¹²³⁴⁵⁶⁷⁸⁹") ?? Inside(node, isInTable);
                case "sub":
                    return Raised(node, "₀₁₂₃₄₅₆₇₈₉") ?? Inside(node, isInTable);
                case "math":
                    return node.Get("alttext") is { Length: > 0 } formula ? MarkdownBlocks.InlineCode(formula) : Inside(node, isInTable);
                case "img":
                    return Picture(node);
                case "li":
                    return $" · {Inside(node, isInTable)}";
                case "a":
                    return Link(node);
                default:
                    string text = Inside(node, isInTable);
                    return Block.Contains(node.Tag) ? $" {text} " : text;
            }
        }

        private string Link(Node node)
        {
            bool isSign = node.All("img").Any() && string.IsNullOrWhiteSpace(PlainOf(node)) && node.All("img").All(IsTiny);
            string text = isSign ? string.Empty : Tidy(Inside(node, isInTable: true));
            bool isHere = node.Get("href") is not { } href || href.StartsWith('#');
            string? target = isHere ? null : LinkPageParser.Resolve(node.Get("href"), baseUri);
            if (text.Length == 0 || target is null || target.StartsWith(page.GetLeftPart(UriPartial.Query) + "#", StringComparison.Ordinal) || text.StartsWith("![", StringComparison.Ordinal))
            {
                return text;
            }

            return $"[{text}](<{target}>)";
        }

        private string Picture(Node image)
        {
            string alt = Escaped(SpacePattern().Replace(image.Get("alt") ?? string.Empty, " ")).Trim();
            string? source = new[] { image.Get("src"), image.Get("data-src"), image.Get("data-original"), FirstOf(image.Get("srcset") ?? image.Get("data-srcset")) }
                .Select(s => LinkPageParser.Resolve(s, baseUri)).FirstOrDefault(s => s is not null);
            // Windows does not draw SVG, and small ones are signs: their text says the same.
            return source is null || IsTiny(image) || new Uri(source).AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || source.Contains("/svg/", StringComparison.Ordinal)
                ? alt
                : $"![{alt}](<{source}>)";
        }

        private static bool IsTiny(Node image) =>
            (int.TryParse(image.Get("width"), out int width) && width < 32) || (int.TryParse(image.Get("height"), out int height) && height < 32);

        private static string? FirstOf(string? sources) => sources?.Split(',')[0].Trim().Split(' ')[0];

        private static string? Raised(Node node, string digits) =>
            PlainOf(node).Trim() is { Length: > 0 and < 6 } text && text.All(char.IsAsciiDigit) ? string.Concat(text.Select(c => digits[c - '0'])) : null;

        private static string PlainOf(Node node) => node.Text + string.Concat(node.Children.Where(c => c.IsText || !Junk.Contains(c.Tag)).Select(PlainOf));

        /// <summary>The marks go inside the spaces: "** bold**" is not bold in Markdown.</summary>
        private static string Around(string mark, string text)
        {
            string inner = text.Trim();
            return inner.Length == 0 ? text : $"{(char.IsWhiteSpace(text[0]) ? " " : string.Empty)}{mark}{inner}{mark}{(char.IsWhiteSpace(text[^1]) ? " " : string.Empty)}";
        }

        private static string Tidy(string text) =>
            LineSpacePattern().Replace(InlineSpacePattern().Replace(text, " "), LineBreak).Trim(' ', LineBreak[0]);

        private static string Prefixed(string text, string first, string others) =>
            text.Length == 0 ? text : first + text.Replace("\n", "\n" + others, StringComparison.Ordinal);

        private static string Escaped(string text)
        {
            var escaped = new StringBuilder(text.Length + 8);
            foreach (char c in text)
            {
                if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|' or '#' or '~' or '^' or '&' or '+' or '=')
                {
                    escaped.Append('\\');
                }

                escaped.Append(c);
            }

            // Only the page's own links are links.
            return escaped.Replace("://", "\\://").Replace("www.", "www\\.").ToString();
        }
    }

    [GeneratedRegex(@"\G[A-Za-z][A-Za-z0-9:-]*")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"""[^""]*""|'[^']*'")]
    private static partial Regex QuotedPattern();

    [GeneratedRegex(@"\shidden(?=[\s=/>])", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenPattern();

    [GeneratedRegex(@"display\s*:\s*none|visibility\s*:\s*hidden", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenStylePattern();

    [GeneratedRegex(
        @"(?<![A-Za-z])(nav|navbar|navbox|navigation|menu|sidebar|breadcrumbs?|cookies?|consent|ads?|advert|advertisement|promo|share|sharing|social|newsletter|subscribe|comments|skip|noprint|toc|editsection|sr-only|visually-?hidden|visuallyhidden|popup|modal|pagination|feedback)(?![A-Za-z])",
        RegexOptions.IgnoreCase)]
    private static partial Regex JunkNamePattern();

    [GeneratedRegex(@"\breference\b|\bfootnote")]
    private static partial Regex ReferencePattern();

    [GeneratedRegex(@"note|tip|warn|callout|admonition|important|alert", RegexOptions.IgnoreCase)]
    private static partial Regex NotePattern();

    [GeneratedRegex(@"\b(?:language|lang|highlight-source)-([A-Za-z0-9+#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LanguagePattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacePattern();

    [GeneratedRegex(@"[ \t\r\f\u00A0]+")]
    private static partial Regex InlineSpacePattern();

    [GeneratedRegex(@" ?\v ?")]
    private static partial Regex LineSpacePattern();

    /// <summary>What would make a line of text a list, a rule or a heading.</summary>
    [GeneratedRegex(@"(?<=^|\n)(?<n>\d*)(?<mark>(?<=\d)[.)](?= )|(?<!\d)-)")]
    private static partial Regex LineStartPattern();

    [GeneratedRegex(@"\A(?:- |\d+\. )")]
    private static partial Regex ListStartPattern();
}
