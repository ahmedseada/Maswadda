using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.CodeHelp;

/// <summary>
/// The names that are in some code, to check by plain rules that a text about it names nothing else. What looks like a name of
/// code: words in backticks, before "(", with a capital inside ("OrderService") or with an underscore ("total_price").
/// </summary>
public sealed partial class CodeNames
{
    // Names of products, and words of commands and of the languages themselves, are no names of this code.
    private static readonly HashSet<string> Common = new(
        ("JavaScript TypeScript GitHub GitLab PowerShell NuGet PyPI NodeJs DotNet macOS MacOS iOS OpenAI YouTube README Main main Console WriteLine ReadLine print println log console len str int float double decimal bool boolean string number "
        + "object list dict set tuple array Array List Dictionary Map Set Promise Task DateTime TimeSpan Guid Exception Error true false null None True False undefined void self this base super new return await async var let const def class "
        + "function func fn public private static internal protected interface enum struct record import from using namespace package export default require module if else for foreach while in is not and or try catch except finally throw raise with as "
        + "dotnet run build test publish restore add project python python3 py pip install npm npx yarn node start java javac mvn gradle go cargo rustc bash sh cd git clone tsc ts js cs rs kt range input open printf fmt Println").Split(' '),
        StringComparer.Ordinal);

    private readonly HashSet<string> _known;

    /// <param name="texts">The code, the paths of its files and the project's name.</param>
    public CodeNames(IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        _known = [.. texts.SelectMany(t => Name().Matches(t).Select(m => m.Value))];
    }

    /// <summary>The text without the sentences, list lines and code blocks that name something which is not in the code, and without headings; and those names.</summary>
    public (string Text, IReadOnlyList<string> Unknown) Check(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var kept = new StringBuilder();
        var unknown = new List<string>();
        List<string>? block = null;
        foreach (string line in WithoutPageFence(text.ReplaceLineEndings("\n").Split('\n')))
        {
            bool isFence = IsFence(line);
            if (block is not null && isFence && line.Trim().Length > 3)
            {
                block.Add("```"); // the next block starts before this one was closed
                KeepBlock(block, kept, unknown);
                block = [line];
                continue;
            }

            if (block is null && !isFence)
            {
                if (!Heading().IsMatch(line)) // the page has its own headings
                {
                    KeepSentences(line, kept, unknown);
                }

                continue;
            }

            if (block is null)
            {
                block = [line];
                continue;
            }

            block.Add(line);
            if (isFence)
            {
                KeepBlock(block, kept, unknown);
                block = null;
            }
        }

        if (block is not null)
        {
            block.Add("```"); // the answer ended inside it
            KeepBlock(block, kept, unknown);
        }

        return (ManyEmptyLines().Replace(kept.ToString(), "\n\n").Trim(), [.. unknown.Distinct()]);
    }

    private static bool IsFence(string line) => line.TrimStart().StartsWith("```", StringComparison.Ordinal);

    /// <summary>Small models put a whole page with its own code blocks into one more block, "```markdown". Its two fences are left out.</summary>
    private static IEnumerable<string> WithoutPageFence(string[] lines)
    {
        bool isInPage = false;
        bool isInBlock = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!IsFence(lines[i]))
            {
                yield return lines[i];
                continue;
            }

            string language = lines[i].Trim()[3..].Trim();
            if (!isInBlock && language is "markdown" or "md" && Array.Find(lines[(i + 1)..], IsFence)?.Trim().Length > 3)
            {
                isInPage = true;
                continue;
            }

            if (isInPage && !isInBlock && language.Length == 0)
            {
                isInPage = false;
                continue;
            }

            isInBlock = language.Length > 0 || !isInBlock;
            yield return lines[i];
        }
    }

    private void KeepSentences(string line, StringBuilder kept, List<string> unknown)
    {
        string start = ListMark().Match(line).Value;
        var sentences = new List<string>();
        foreach (string sentence in SentenceEnd().Split(line[start.Length..]))
        {
            string[] wrong = [.. InText(sentence).Where(IsUnknown)];
            unknown.AddRange(wrong);
            if (wrong.Length == 0)
            {
                sentences.Add(sentence);
            }
        }

        string left = string.Join(' ', sentences).TrimEnd();
        if (left.Length > 0 || line.Trim().Length == 0)
        {
            kept.Append(left.Length > 0 ? start : string.Empty).Append(left).Append('\n');
        }
    }

    private void KeepBlock(List<string> block, StringBuilder kept, List<string> unknown)
    {
        string code = string.Join('\n', block.Skip(1).SkipLast(1));
        string plain = Quoted().Replace(CommentLine().Replace(code, string.Empty), "\"\"");
        HashSet<string> made = [.. Assigned().Matches(plain).Select(m => m.Groups["name"].Value)]; // "cart = Cart()" makes its own cart
        string[] wrong = [.. LooksLikeCode(plain).Where(n => !made.Contains(n) && IsUnknown(n))];
        unknown.AddRange(wrong);
        if (wrong.Length == 0 && code.Trim().Length > 0)
        {
            kept.Append(string.Join('\n', block)).Append('\n');
        }
    }

    private bool IsUnknown(string name) => !_known.Contains(name) && !Common.Contains(name);

    private static IEnumerable<string> InText(string sentence) =>
        InBackticks().Matches(sentence).SelectMany(m => Name().Matches(Quoted().Replace(m.Groups["code"].Value, "\"\"")).Select(n => n.Value))
            .Concat(LooksLikeCode(InBackticks().Replace(sentence, " ")));

    private static IEnumerable<string> LooksLikeCode(string text) =>
        Name().Matches(text).Where(m => (m.Index + m.Length < text.Length && text[m.Index + m.Length] == '(' && !text.AsSpan(m.Index + m.Length).StartsWith("(s)", StringComparison.Ordinal))
            || InnerCapital().IsMatch(m.Value) || m.Value.Trim('_').Contains('_', StringComparison.Ordinal)).Select(m => m.Value);

    [GeneratedRegex(@"(?<![A-Za-z0-9_])[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Name();

    [GeneratedRegex("[a-z0-9][A-Z]")]
    private static partial Regex InnerCapital();

    [GeneratedRegex("`(?<code>[^`]+)`")]
    private static partial Regex InBackticks();

    [GeneratedRegex(@"""[^""\n]*""|'[^'\n]*'")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"(?m)^\s*(?://|#).*$|\s//.*$|\s#\s.*$")]
    private static partial Regex CommentLine();

    [GeneratedRegex(@"(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?::\s*[\w<>\[\], ]+)?(?:=(?!=)|:=|\sin\s)")]
    private static partial Regex Assigned();

    [GeneratedRegex(@"^\s*(?:[-*•]\s+|\d+[.)]\s+)?")]
    private static partial Regex ListMark();

    [GeneratedRegex(@"(?<=[.!?؟])\s+(?=\S)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s")]
    private static partial Regex Heading();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyEmptyLines();
}
