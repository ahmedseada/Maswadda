using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Voice;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Study;

/// <summary>A question and answer found in text, before it is bound to a card.</summary>
public sealed record QuestionAnswerPair(string Question, string Answer, FlashcardOrigin Origin);

/// <summary>
/// Finds flashcards in a card's structure (L4.13): "Q: … / A: …" (and Arabic "س: … / ج: …") lines, "question? answer",
/// "term — definition" rows in notes, bullets and tasks, tree nodes with children, and table rows (first column →
/// the others). Secret cards and code never produce flashcards.
/// </summary>
public static partial class FlashcardExtractor
{
    /// <summary>A term longer than this is not taken as the left side of "term: definition".</summary>
    public const int MaxTermLength = 80;

    /// <summary>The flashcards in <paramref name="card"/> (empty when it has no Q/A structure).</summary>
    public static IReadOnlyList<Flashcard> Extract(CardContent card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.IsSecret)
        {
            return [];
        }

        IReadOnlyList<QuestionAnswerPair> pairs = card.Type switch
        {
            CanvasItemType.Text or CanvasItemType.Callout or CanvasItemType.Markdown => FromProse(card.Text),
            CanvasItemType.Code when CardStructure.IsMarkdownLanguage(card.CodeLanguage) => FromProse(card.Text),
            CanvasItemType.BulletList => FromLines(CardStructure.BulletRows(card.Text)),
            CanvasItemType.TaskList => FromLines(CardStructure.TaskRows(card.Text).Select(r => r.Text).ToList()),
            CanvasItemType.TreeView => FromOutline(CardStructure.OutlineNodes(card.Text)),
            CanvasItemType.Table => FromTable(CardStructure.Table(card.Text)),
            CanvasItemType.Frame or CanvasItemType.SectionHeader => FromProse(CardStructure.FrameDescription(card.Text)),
            _ => []
        };

        return Bind(card, pairs, FlashcardOrigin.QuestionAnswer);
    }

    /// <summary>Turns pairs into flashcards of <paramref name="card"/>, dropping duplicate questions.</summary>
    public static IReadOnlyList<Flashcard> Bind(CardContent card, IEnumerable<QuestionAnswerPair> pairs, FlashcardOrigin? forceOrigin = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(pairs);
        var result = new List<Flashcard>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (QuestionAnswerPair pair in pairs)
        {
            string question = pair.Question.Trim();
            string answer = pair.Answer.Trim();
            if (question.Length == 0 || answer.Length == 0)
            {
                continue;
            }

            string key = Flashcard.MakeKey(card.Id, question);
            if (!seen.Add(key))
            {
                continue;
            }

            FlashcardOrigin origin = forceOrigin == FlashcardOrigin.Generated ? FlashcardOrigin.Generated : pair.Origin;
            result.Add(new Flashcard(key, card.BoardId, card.Id, question, answer, SpokenLanguage.Detect($"{question}\n{answer}"), origin, card.Title));
        }

        return result;
    }

    /// <summary>
    /// Q/A pairs in a note's prose. A lone "Label: text" line is ordinary writing, not a glossary, so term–definition rows
    /// count only when the note has at least two of them (or labelled Q/A pairs).
    /// </summary>
    public static IReadOnlyList<QuestionAnswerPair> FromProse(string? text)
    {
        IReadOnlyList<QuestionAnswerPair> pairs = FromLines(CardStructure.Lines(CardStructure.StripMarkdown(text)));
        int terms = pairs.Count(p => p.Origin == FlashcardOrigin.TermDefinition);
        return terms == 1 ? pairs.Where(p => p.Origin != FlashcardOrigin.TermDefinition).ToList() : pairs;
    }

    /// <summary>Q/A pairs in plain lines: Q:/A: blocks first, then "question? answer", then "term — definition".</summary>
    public static IReadOnlyList<QuestionAnswerPair> FromLines(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var pairs = new List<QuestionAnswerPair>();
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            Match q = QuestionLabel().Match(line);
            if (q.Success)
            {
                string rest = line[q.Length..].Trim();
                Match inlineAnswer = InlineAnswerLabel().Match(rest);
                if (inlineAnswer.Success)
                {
                    pairs.Add(new QuestionAnswerPair(rest[..inlineAnswer.Index].Trim(), rest[(inlineAnswer.Index + inlineAnswer.Length)..].Trim(), FlashcardOrigin.QuestionAnswer));
                    continue;
                }

                // The answer is on the following line(s), labelled "A:" / "ج:", up to the next question or a blank.
                var question = new StringBuilder(rest);
                int j = i + 1;
                while (j < lines.Count && !AnswerLabel().IsMatch(lines[j].Trim()) && !QuestionLabel().IsMatch(lines[j].Trim()))
                {
                    question.Append(' ').Append(lines[j].Trim());
                    j++;
                }

                if (j < lines.Count && AnswerLabel().Match(lines[j].Trim()) is { Success: true } a)
                {
                    var answer = new StringBuilder(lines[j].Trim()[a.Length..].Trim());
                    int k = j + 1;
                    while (k < lines.Count && !QuestionLabel().IsMatch(lines[k].Trim()) && !AnswerLabel().IsMatch(lines[k].Trim()))
                    {
                        answer.Append(' ').Append(lines[k].Trim());
                        k++;
                    }

                    pairs.Add(new QuestionAnswerPair(question.ToString(), answer.ToString(), FlashcardOrigin.QuestionAnswer));
                    i = k - 1;
                }

                continue;
            }

            if (AnswerLabel().IsMatch(line))
            {
                continue; // an answer without its question
            }

            if (TrySplitQuestionMark(line, out string qText, out string aText))
            {
                pairs.Add(new QuestionAnswerPair(qText, aText, FlashcardOrigin.QuestionAnswer));
                continue;
            }

            if (TrySplitTermDefinition(line, out string term, out string definition))
            {
                pairs.Add(new QuestionAnswerPair(term, definition, FlashcardOrigin.TermDefinition));
            }
        }

        return pairs;
    }

    /// <summary>Tree nodes with children become "node → its children"; rows that are "term — definition" count too.</summary>
    public static IReadOnlyList<QuestionAnswerPair> FromOutline(IReadOnlyList<OutlineNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var pairs = new List<QuestionAnswerPair>();
        for (int i = 0; i < nodes.Count; i++)
        {
            var children = new List<string>();
            for (int j = i + 1; j < nodes.Count && nodes[j].Depth > nodes[i].Depth; j++)
            {
                if (nodes[j].Depth == nodes[i].Depth + 1)
                {
                    children.Add(nodes[j].Text.Trim());
                }
            }

            if (children.Count > 0)
            {
                bool arabic = SpokenLanguage.IsArabic(SpokenLanguage.Detect(nodes[i].Text));
                pairs.Add(new QuestionAnswerPair(nodes[i].Text.Trim(), string.Join(arabic ? "، " : "; ", children), FlashcardOrigin.Outline));
            }
            else if (TrySplitTermDefinition(nodes[i].Text, out string term, out string definition))
            {
                pairs.Add(new QuestionAnswerPair(term, definition, FlashcardOrigin.TermDefinition));
            }
        }

        return pairs;
    }

    /// <summary>
    /// Table rows: with two columns, first → second; with more, one card per other column ("row — header?" → cell). With a
    /// header row the question names the column.
    /// </summary>
    public static IReadOnlyList<QuestionAnswerPair> FromTable(TableGrid? grid)
    {
        var pairs = new List<QuestionAnswerPair>();
        if (grid is null || grid.ColumnCount < 2)
        {
            return pairs;
        }

        foreach (IReadOnlyList<string> row in grid.Rows)
        {
            if (row.Count < 2 || row[0].Trim().Length == 0)
            {
                continue;
            }

            string subject = row[0].Trim();
            for (int c = 1; c < row.Count; c++)
            {
                string cell = row[c].Trim();
                if (cell.Length == 0)
                {
                    continue;
                }

                string? header = grid.Header is not null && c < grid.Header.Count && grid.Header[c].Trim().Length > 0 ? grid.Header[c].Trim() : null;
                bool arabic = SpokenLanguage.IsArabic(SpokenLanguage.Detect($"{subject} {header}"));
                string question = header is null
                    ? (row.Count == 2 ? subject : $"{subject} ({c + 1})")
                    : $"{subject} — {header}{(arabic ? "؟" : "?")}";
                pairs.Add(new QuestionAnswerPair(question, cell, FlashcardOrigin.TableRow));
            }
        }

        return pairs;
    }

    /// <summary>Parses a model's reply of "Q: … / A: …" lines (generated flashcards).</summary>
    public static IReadOnlyList<QuestionAnswerPair> ParseGenerated(string? reply)
    {
        IReadOnlyList<QuestionAnswerPair> pairs = FromLines(CardStructure.Lines(reply));
        return pairs.Where(p => p.Origin == FlashcardOrigin.QuestionAnswer)
            .Select(p => p with { Origin = FlashcardOrigin.Generated })
            .ToList();
    }

    /// <summary>The prompt read aloud and shown: a term becomes "What is …?" / "ما معنى …؟"; questions stay as written.</summary>
    public static string PromptFor(Flashcard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Origin != FlashcardOrigin.TermDefinition && card.Origin != FlashcardOrigin.Outline)
        {
            return card.Question;
        }

        bool arabic = SpokenLanguage.IsArabic(card.Language);
        string term = card.Question.TrimEnd('?', '؟', ':', '.');
        return card.Origin == FlashcardOrigin.Outline
            ? (arabic ? $"ما الذي يندرج تحت: {term}؟" : $"What belongs under “{term}”?")
            : (arabic ? $"ما معنى: {term}؟" : $"What is {term}?");
    }

    private static bool TrySplitQuestionMark(string line, out string question, out string answer)
    {
        question = answer = string.Empty;
        int mark = line.IndexOfAny(['?', '؟']);
        if (mark <= 0 || mark >= line.Length - 1)
        {
            return false;
        }

        string after = line[(mark + 1)..].Trim().TrimStart('-', '—', '–', ':', '=', '>').Trim();
        if (after.Length == 0 || after.IndexOfAny(['?', '؟']) >= 0)
        {
            return false;
        }

        question = line[..(mark + 1)].Trim();
        answer = after;
        return question.Length > 1;
    }

    private static bool TrySplitTermDefinition(string line, out string term, out string definition)
    {
        term = definition = string.Empty;
        Match m = TermSeparator().Match(line);
        if (!m.Success || m.Index == 0)
        {
            return false;
        }

        string left = line[..m.Index].Trim();
        string right = line[(m.Index + m.Length)..].Trim();
        if (left.Length == 0 || right.Length == 0 || left.Length > MaxTermLength || left.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 8)
        {
            return false;
        }

        // Not a time ("10: 30"); URLs never match because the colon must be followed by a space.
        if (m.Value.Trim() == ":" && char.IsDigit(left[^1]) && char.IsDigit(right[0]))
        {
            return false;
        }

        if (!left.Any(char.IsLetter) || !right.Any(char.IsLetterOrDigit))
        {
            return false;
        }

        term = left;
        definition = right;
        return true;
    }

    [GeneratedRegex(@"^(?:Q|Question|س|سؤال|السؤال)\s*[:.)\-]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionLabel();

    [GeneratedRegex(@"^(?:A|Answer|ج|جواب|الجواب|الإجابة|اجابة)\s*[:.)\-]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerLabel();

    [GeneratedRegex(@"\s(?:/\s*)?(?:A|Answer|ج|الجواب)\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex InlineAnswerLabel();

    [GeneratedRegex(@"\s[—–]\s|\s-\s|\s?[—–]\s?|\s*=>\s*|\s*->\s*|\s=\s|:\s")]
    private static partial Regex TermSeparator();
}
