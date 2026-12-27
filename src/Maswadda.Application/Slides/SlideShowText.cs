using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements;

namespace Maswadda.Application.Slides;

/// <summary>
/// A slide show as the Markdown text of its card: a heading for the show and one for each slide, a list of points, and links to
/// the cards. The text is all there is, so it can also be edited as text.
/// </summary>
public static partial class SlideShowText
{
    /// <summary>In the card's metadata: <see cref="WholePad"/>, or the ids of the cards the slides are made from.</summary>
    public const string Mark = "slides";

    public const string WholePad = "pad";

    /// <param name="titleOf">The name of a card for its link; null for a card that is gone, whose link is left out.</param>
    public static string Write(SlideShow show, Guid boardId, Func<Guid, string?> titleOf)
    {
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(titleOf);
        var text = new StringBuilder($"# {Line(show.Title)}".TrimEnd()).Append('\n');
        foreach (Slide slide in show.Slides)
        {
            text.Append('\n').Append($"## {Line(slide.Title)}".TrimEnd()).Append('\n');
            foreach (string point in slide.Points.Select(Line).Where(p => p.Length > 0))
            {
                text.Append("- ").Append(point).Append('\n');
            }

            string[] links = [.. slide.Cards.Select(id => titleOf(id) is { } title ? $"[{LinkName(title)}]({CardLink.To(boardId, id)})" : null).OfType<string>()];
            if (links.Length > 0)
            {
                text.Append('\n').Append(string.Join(" · ", links)).Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>Reads what <see cref="Write"/> wrote, with the user's changes. A line that is no heading, point or link is a point.</summary>
    public static SlideShow Read(string? text)
    {
        string title = string.Empty;
        var slides = new List<(string Title, List<string> Points, List<Guid> Cards)>();
        foreach (string line in (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (line == "##" || line.StartsWith("## ", StringComparison.Ordinal))
            {
                slides.Add((line[2..].Trim(), [], []));
            }
            else if (slides.Count == 0)
            {
                // The title slide has nothing but its title.
                title = title.Length > 0 ? title : line.TrimStart('#').Trim();
            }
            else if (Link().Matches(line) is { Count: > 0 } links && !line.StartsWith("- ", StringComparison.Ordinal))
            {
                slides[^1].Cards.AddRange(links.Select(l => CardLink.TryParse(l.Groups[1].Value, out _, out Guid id) ? id : Guid.Empty).Where(id => id != Guid.Empty));
            }
            else
            {
                slides[^1].Points.Add(line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) ? line[2..].Trim() : line);
            }
        }

        return new SlideShow(title, [.. slides.Select(s => new Slide(s.Title, s.Points, s.Cards))]);
    }

    private static string Line(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string LinkName(string title) => Line(title).Replace('[', '(').Replace(']', ')') is { Length: > 0 } name ? name : "…";

    [GeneratedRegex(@"\]\((maswadda://[^)\s]+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Link();
}
