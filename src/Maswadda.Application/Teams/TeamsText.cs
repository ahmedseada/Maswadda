using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Calendar;

namespace Maswadda.Application.Teams;

/// <summary>Something that hangs on a message.</summary>
/// <param name="IsQuote">The message that this one answers; <paramref name="Name"/> is then "who: what".</param>
public sealed record TeamsAttachment(string Id, string Name, bool IsQuote);

/// <summary>
/// The HTML of a Teams message as text and links. Only the tags named here mean something; all else in the HTML is dropped, so
/// nothing of it can be run or loaded. One pass over the text, whatever is in it.
/// </summary>
public static partial class TeamsText
{
    private const int Longest = 60_000;
    private const int LongestTag = 6_000;
    private const int LongestAddress = 2_000;

    public static IReadOnlyList<TeamsPart> FromHtml(string? html, IReadOnlyList<TeamsAttachment>? attachments = null) =>
        new Reader(attachments ?? []).Read(Cut(html));

    public static IReadOnlyList<TeamsPart> FromText(string? text, IReadOnlyList<TeamsAttachment>? attachments = null)
    {
        var reader = new Reader(attachments ?? []);
        reader.Add(Cut(text));
        return reader.Finish();
    }

    /// <summary>A web address that may be opened, or null.</summary>
    public static string? SafeAddress(string? address) =>
        address is { Length: > 0 and <= LongestAddress } && Uri.TryCreate(address.Trim(), UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.UserInfo.Length == 0 && uri.Host.Length > 0 ? uri.AbsoluteUri : null;

    private static string Cut(string? text) => text is null ? string.Empty : text.Length <= Longest ? text : text[..Longest] + "…";

    [GeneratedRegex("""([A-Za-z][\w:\-]*)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))""")]
    private static partial Regex Attribute();

    [GeneratedRegex("""https?://[^\s<>"“”«»]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    private sealed class Reader(IReadOnlyList<TeamsAttachment> attachments)
    {
        private readonly List<TeamsPart> _parts = [];
        private readonly StringBuilder _text = new();
        private readonly HashSet<string> _shown = [];
        private string? _link;
        private bool _isInLink;
        private int _keepsLines;
        private char _last = '\n';

        public IReadOnlyList<TeamsPart> Read(string html)
        {
            int at = 0;
            while (at < html.Length)
            {
                int open = html.IndexOf('<', at);
                if (open < 0 || open + 1 >= html.Length)
                {
                    AddHtml(html[at..]);
                    break;
                }

                AddHtml(html[at..open]);
                if (!(char.IsAsciiLetter(html[open + 1]) || html[open + 1] is '/' or '!' or '?'))
                {
                    Add("<"); // "a < b"
                    at = open + 1;
                    continue;
                }

                int close = html.AsSpan(open).StartsWith("<!--", StringComparison.Ordinal) ? html.IndexOf("-->", open, StringComparison.Ordinal) + 2 : EndOfTag(html, open);
                if (close <= open + 1)
                {
                    break; // a tag that never ends: what follows can't be told from it
                }

                string tag = html[(open + 1)..close];
                at = close + 1;
                string name = NameOf(tag);
                if (name is "script" or "style" or "head" or "title" or "iframe" or "object" or "noscript" or "template" or "svg")
                {
                    int end = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                    at = end < 0 ? html.Length : end;
                    continue;
                }

                Tag(name, tag);
            }

            return Finish();
        }

        public void Add(string text)
        {
            foreach (char c in text)
            {
                if (c is '\r' || (c != '\n' && c != '\t' && (char.IsControl(c) || OutsideText.IsHidden(c))))
                {
                    continue;
                }

                _text.Append(c);
                _last = c;
            }
        }

        public IReadOnlyList<TeamsPart> Finish()
        {
            EndLink();
            foreach (TeamsAttachment attachment in attachments.Where(a => !_shown.Contains(a.Id)))
            {
                Show(attachment);
            }

            Flush();
            Trim();
            return _parts;
        }

        /// <summary>The end of the tag; a ">" inside quotes is not it.</summary>
        private static int EndOfTag(string html, int open)
        {
            char quote = '\0';
            for (int i = open + 1; i < html.Length; i++)
            {
                char c = html[i];
                if (quote != '\0')
                {
                    quote = c == quote ? '\0' : quote;
                }
                else if (c == '>')
                {
                    return i;
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
            }

            return -1;
        }

        private static string NameOf(string tag)
        {
            int end = tag.StartsWith('/') ? 1 : 0;
            while (end < tag.Length && (char.IsAsciiLetterOrDigit(tag[end]) || tag[end] == '-'))
            {
                end++;
            }

            return tag[..end].ToLowerInvariant();
        }

        private static string Of(string tag, string attribute)
        {
            if (tag.Length <= LongestTag)
            {
                foreach (Match match in Attribute().Matches(tag))
                {
                    if (match.Groups[1].ValueSpan.Equals(attribute, StringComparison.OrdinalIgnoreCase))
                    {
                        return WebUtility.HtmlDecode(string.Concat(match.Groups[2].Value, match.Groups[3].Value, match.Groups[4].Value));
                    }
                }
            }

            return string.Empty;
        }

        private void Tag(string name, string tag)
        {
            switch (name)
            {
                case "br":
                    Add("\n");
                    break;
                case "p" or "/p" or "div" or "/div" or "tr" or "/tr" or "ul" or "/ul" or "ol" or "/ol" or "/li" or "/blockquote" or "hr" or "h1" or "/h1" or "h2" or "/h2" or "h3" or "/h3":
                    NewLine();
                    break;
                case "pre" or "codeblock":
                    NewLine();
                    _keepsLines++;
                    break;
                case "/pre" or "/codeblock":
                    _keepsLines = Math.Max(0, _keepsLines - 1);
                    NewLine();
                    break;
                case "li":
                    NewLine();
                    Add("• ");
                    break;
                case "blockquote":
                    NewLine();
                    Add("> ");
                    break;
                case "/td" or "/th":
                    Add("  ");
                    break;
                case "at":
                    Add("@");
                    break;
                case "a":
                    EndLink();
                    Flush();
                    _isInLink = true;
                    _link = SafeAddress(Of(tag, "href"));
                    break;
                case "/a":
                    EndLink();
                    break;
                case "emoji":
                    Add(Of(tag, "alt"));
                    break;
                case "img":
                    Picture(tag);
                    break;
                case "attachment":
                    if (attachments.FirstOrDefault(a => a.Id == Of(tag, "id")) is { } attachment && _shown.Add(attachment.Id))
                    {
                        EndLink();
                        Show(attachment);
                    }

                    break;
            }
        }

        private void Picture(string tag)
        {
            string alt = Of(tag, "alt").Trim();
            if (Of(tag, "itemtype").Contains("emoji", StringComparison.OrdinalIgnoreCase) && alt.Length is > 0 and < 30)
            {
                Add(alt);
                return;
            }

            EndLink();
            Flush();
            _parts.Add(new TeamsPart("Picture", OpensTeams: true));
            _last = 'e';
        }

        private void Show(TeamsAttachment attachment)
        {
            NewLine();
            if (attachment.IsQuote)
            {
                Add("> " + attachment.Name);
                NewLine();
                return;
            }

            Flush();
            _parts.Add(new TeamsPart(attachment.Name, OpensTeams: true));
            _last = 'e';
        }

        /// <summary>Line breaks in the HTML itself mean a space, as in a browser.</summary>
        private void AddHtml(string html)
        {
            string text = WebUtility.HtmlDecode(html);
            if (_keepsLines > 0)
            {
                Add(text);
                return;
            }

            foreach (char c in text)
            {
                bool isSpace = c is ' ' or '\n' or '\r' or '\t' or '\u00A0';
                if (!isSpace)
                {
                    Add(c.ToString());
                }
                else if (_last is not (' ' or '\n'))
                {
                    Add(" ");
                }
            }
        }

        private void NewLine()
        {
            if (_last != '\n')
            {
                Add("\n");
            }
        }

        private void EndLink()
        {
            if (!_isInLink)
            {
                return;
            }

            _isInLink = false;
            string label = _text.ToString().Trim();
            if (_link is { } address)
            {
                _text.Clear();
                _parts.Add(new TeamsPart(label.Length == 0 || IsAnother(label, address) ? address : label, address));
                _last = 'e';
            }

            _link = null;
        }

        /// <summary>The text names one address and the link leads to another: the real one is shown.</summary>
        private static bool IsAnother(string label, string address)
        {
            string text = label.Contains("://", StringComparison.Ordinal) ? label : label.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + label : string.Empty;
            return text.Length > 0 && !(Uri.TryCreate(text, UriKind.Absolute, out Uri? shown) && string.Equals(Bare(shown.Host), Bare(new Uri(address).Host), StringComparison.OrdinalIgnoreCase));

            static string Bare(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
        }

        /// <summary>Ends a piece of plain text; web addresses written in it become links.</summary>
        private void Flush()
        {
            if (_text.Length == 0)
            {
                return;
            }

            string text = _text.ToString();
            _text.Clear();
            int at = 0;
            foreach (Match match in Address().Matches(text))
            {
                string found = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'', '،', '؛', '؟');
                if (SafeAddress(found) is not { } address)
                {
                    continue;
                }

                if (match.Index > at)
                {
                    _parts.Add(new TeamsPart(text[at..match.Index]));
                }

                _parts.Add(new TeamsPart(found, address));
                at = match.Index + found.Length;
            }

            if (at < text.Length)
            {
                _parts.Add(new TeamsPart(text[at..]));
            }
        }

        private void Trim()
        {
            while (_parts.Count > 0 && _parts[0] is { Address: null, OpensTeams: false } first)
            {
                string text = first.Text.TrimStart();
                if (text.Length > 0)
                {
                    _parts[0] = first with { Text = text };
                    break;
                }

                _parts.RemoveAt(0);
            }

            while (_parts.Count > 0 && _parts[^1] is { Address: null, OpensTeams: false } last)
            {
                string text = last.Text.TrimEnd();
                if (text.Length > 0)
                {
                    _parts[^1] = last with { Text = text };
                    break;
                }

                _parts.RemoveAt(_parts.Count - 1);
            }
        }
    }
}
