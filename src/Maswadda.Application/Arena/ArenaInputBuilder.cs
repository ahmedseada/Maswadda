using System.Text.RegularExpressions;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Arena;

/// <summary>A card as the arena reads it (UI-free).</summary>
/// <param name="Id">The card.</param>
/// <param name="Type">Its element type.</param>
/// <param name="Title">Its title.</param>
/// <param name="Text">Its text content (plain text, code, transcript …).</param>
/// <param name="FilePath">Its file resolved to an absolute path, for audio and image cards.</param>
/// <param name="CodeLanguage">Its code language, for code cards.</param>
public sealed record ArenaCard(Guid Id, CanvasItemType Type, string Title, string? Text, string? FilePath, string? CodeLanguage);

/// <summary>A connection between two cards, which links an input card to its reference card.</summary>
public sealed record ArenaLink(Guid SourceId, Guid TargetId, string? Label);

/// <summary>The inputs built from the chosen cards, with a note for every card that gave none (or no reference).</summary>
public sealed record ArenaInputSet(IReadOnlyList<ArenaInput> Inputs, IReadOnlyList<string> Notes);

/// <summary>
/// Builds arena inputs from board cards (L4.10): prompts from text cards, Q/A pairs, audio and image cards with their
/// linked reference cards, and held-out lines from code cards.
/// </summary>
/// <remarks>
/// A reference card is a text card connected to the input card whose title or connection label says what it is
/// ("Reference", "Expected", "Answer", "Transcript", "Ground truth", Arabic "مرجع"/"إجابة"/"نص"). Reference cards are never
/// inputs themselves. WAVE2-MERGE: (N model-arena) read card text through F's base element view model (AI context text,
/// which returns nothing for Secret cards) instead of raw TextContent.
/// </remarks>
public static partial class ArenaInputBuilder
{
    /// <summary>Text-bearing element types (Secret and media types are never read as text).</summary>
    public static readonly IReadOnlySet<CanvasItemType> TextTypes = new HashSet<CanvasItemType>
    {
        CanvasItemType.Text,
        CanvasItemType.Code,
        CanvasItemType.BulletList,
        CanvasItemType.TreeView,
        CanvasItemType.TaskList,
        CanvasItemType.Markdown,
        CanvasItemType.SectionHeader,
        CanvasItemType.Callout
    };

    private static readonly string[] ReferenceWords =
    [
        "reference", "expected", "answer", "transcript", "ground truth", "groundtruth", "gold",
        "مرجع", "إجابة", "اجابة", "الجواب", "نص صحيح", "النص الصحيح", "تفريغ"
    ];

    /// <summary>
    /// The inputs for <paramref name="task"/> from <paramref name="chosen"/> (the selected cards, or the whole board),
    /// looking up reference cards among <paramref name="board"/> through <paramref name="links"/>.
    /// </summary>
    public static ArenaInputSet Build(
        ArenaTaskKind task,
        IReadOnlyList<ArenaCard> chosen,
        IReadOnlyList<ArenaCard> board,
        IReadOnlyList<ArenaLink> links,
        ArenaRunSettings settings)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(settings);

        var cardsById = new Dictionary<Guid, ArenaCard>();
        foreach (ArenaCard card in board.Concat(chosen))
        {
            cardsById.TryAdd(card.Id, card);
        }

        // Cards serving as references for some other chosen card are not inputs.
        var referenceIds = new HashSet<Guid>();
        foreach (ArenaCard card in chosen)
        {
            if (FindReference(card, cardsById, links) is { } reference)
            {
                referenceIds.Add(reference.Id);
            }
        }

        var inputs = new List<ArenaInput>();
        var notes = new List<string>();
        int cap = Math.Clamp(settings.MaxInputs, 1, 200);
        foreach (ArenaCard card in chosen)
        {
            if (referenceIds.Contains(card.Id))
            {
                continue;
            }

            ArenaCard? reference = FindReference(card, cardsById, links);
            int before = inputs.Count;
            switch (task)
            {
                case ArenaTaskKind.Chat:
                    AddChat(card, reference, inputs);
                    break;
                case ArenaTaskKind.QuestionAnswer:
                    AddQuestions(card, reference, inputs, notes);
                    break;
                case ArenaTaskKind.Transcription:
                    AddMedia(task, card, reference, CanvasItemType.Audio, "audio", "transcript", inputs, notes);
                    break;
                case ArenaTaskKind.Ocr:
                    AddMedia(task, card, reference, CanvasItemType.Image, "image", "ground-truth text", inputs, notes);
                    break;
                case ArenaTaskKind.FillInMiddle:
                    AddCodeHoles(card, Math.Clamp(settings.FimHeldOutLines, 1, 10), inputs, notes);
                    break;
            }

            if (inputs.Count == before && !notes.Any(n => n.StartsWith(Label(card), StringComparison.Ordinal)))
            {
                notes.Add($"{Label(card)}: not used for {ArenaTaskCatalog.Get(task).DisplayName}.");
            }
        }

        if (inputs.Count > cap)
        {
            notes.Add($"Using the first {cap} of {inputs.Count} inputs.");
            inputs = inputs.Take(cap).ToList();
        }

        return new ArenaInputSet(inputs, notes);
    }

    /// <summary>The text card linked to <paramref name="card"/> as its reference, or null.</summary>
    public static ArenaCard? FindReference(ArenaCard card, IReadOnlyDictionary<Guid, ArenaCard> cardsById, IReadOnlyList<ArenaLink> links)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArenaCard? byTitle = null;
        foreach (ArenaLink link in links)
        {
            Guid otherId = link.SourceId == card.Id ? link.TargetId : link.TargetId == card.Id ? link.SourceId : Guid.Empty;
            if (otherId == Guid.Empty || !cardsById.TryGetValue(otherId, out ArenaCard? other)
                || !TextTypes.Contains(other.Type) || string.IsNullOrWhiteSpace(other.Text))
            {
                continue;
            }

            if (IsReferenceWord(link.Label))
            {
                return other;
            }

            if (byTitle is null && IsReferenceWord(other.Title) && !IsReferenceWord(card.Title))
            {
                byTitle = other;
            }
        }

        return byTitle;
    }

    /// <summary>The question/answer pairs written in <paramref name="text"/> as "Q: … / A: …" (also Question/Answer, س/ج).</summary>
    public static IReadOnlyList<(string Question, string Answer)> ParseQuestionAnswers(string? text)
    {
        var pairs = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return pairs;
        }

        string? question = null;
        var answer = new List<string>();
        bool inAnswer = false;

        void Flush()
        {
            if (question is not null && answer.Count > 0)
            {
                string joined = string.Join("\n", answer).Trim();
                if (joined.Length > 0)
                {
                    pairs.Add((question.Trim(), joined));
                }
            }

            question = null;
            answer.Clear();
            inAnswer = false;
        }

        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            Match q = QuestionPrefix().Match(line);
            if (q.Success)
            {
                Flush();
                question = line[q.Length..].Trim();
                continue;
            }

            Match a = AnswerPrefix().Match(line);
            if (a.Success && question is not null)
            {
                inAnswer = true;
                answer.Add(line[a.Length..].Trim());
                continue;
            }

            if (inAnswer)
            {
                answer.Add(line);
            }
            else if (question is not null && line.Length > 0)
            {
                question += " " + line;
            }
        }

        Flush();
        return pairs;
    }

    /// <summary>
    /// Up to three holes in <paramref name="code"/>: <paramref name="heldOutLines"/> lines starting at a quarter, half and
    /// three quarters of its non-blank lines; each with the code before and after it.
    /// </summary>
    public static IReadOnlyList<(int Line, string Prefix, string Middle, string Suffix)> HoldOutLines(string? code, int heldOutLines)
    {
        var holes = new List<(int, string, string, string)>();
        if (string.IsNullOrWhiteSpace(code))
        {
            return holes;
        }

        string[] lines = code.Replace("\r\n", "\n").Split('\n');
        List<int> candidates = [.. Enumerable.Range(0, lines.Length).Where(i => lines[i].Trim().Length > 1)];
        if (candidates.Count < 3)
        {
            return holes;
        }

        int count = Math.Clamp(heldOutLines, 1, 10);
        var used = new HashSet<int>();
        foreach (double share in new[] { 0.5, 0.25, 0.75 })
        {
            int start = candidates[Math.Clamp((int)Math.Round(share * (candidates.Count - 1)), 1, candidates.Count - 1)];
            int end = Math.Min(lines.Length, start + count);
            if (start == 0 || Enumerable.Range(start, end - start).Any(used.Contains))
            {
                continue;
            }

            for (int i = start; i < end; i++)
            {
                used.Add(i);
            }

            string prefix = string.Join("\n", lines[..start]) + "\n";
            string middle = string.Join("\n", lines[start..end]);
            string suffix = end < lines.Length ? "\n" + string.Join("\n", lines[end..]) : string.Empty;
            holes.Add((start + 1, prefix, middle, suffix));
        }

        return [.. holes.OrderBy(h => h.Item1)];
    }

    private static void AddChat(ArenaCard card, ArenaCard? reference, List<ArenaInput> inputs)
    {
        if (!TextTypes.Contains(card.Type) || string.IsNullOrWhiteSpace(card.Text))
        {
            return;
        }

        inputs.Add(new ArenaInput(card.Id.ToString("N"), ArenaTaskKind.Chat, Label(card), card.Text.Trim(), null, null, null, null,
            reference?.Text?.Trim(), reference?.Title, Sources(card, reference)));
    }

    private static void AddQuestions(ArenaCard card, ArenaCard? reference, List<ArenaInput> inputs, List<string> notes)
    {
        if (!TextTypes.Contains(card.Type))
        {
            return;
        }

        IReadOnlyList<(string Question, string Answer)> pairs = ParseQuestionAnswers(card.Text);
        if (pairs.Count == 0 && reference is not null && !string.IsNullOrWhiteSpace(card.Text ?? card.Title))
        {
            string question = string.IsNullOrWhiteSpace(card.Text) ? card.Title : card.Text!;
            pairs = [(question.Trim(), reference.Text!.Trim())];
        }

        if (pairs.Count == 0)
        {
            notes.Add($"{Label(card)}: no \"Q: … / A: …\" lines and no linked answer card.");
            return;
        }

        for (int i = 0; i < pairs.Count; i++)
        {
            string id = pairs.Count == 1 ? card.Id.ToString("N") : $"{card.Id:N}#{i + 1}";
            string title = pairs.Count == 1 ? Label(card) : $"{Label(card)} · Q{i + 1}";
            inputs.Add(new ArenaInput(id, ArenaTaskKind.QuestionAnswer, title, pairs[i].Question, null, null, null, null,
                pairs[i].Answer, reference?.Title ?? "Answer line", Sources(card, reference)));
        }
    }

    private static void AddMedia(
        ArenaTaskKind task,
        ArenaCard card,
        ArenaCard? reference,
        CanvasItemType mediaType,
        string noun,
        string referenceNoun,
        List<ArenaInput> inputs,
        List<string> notes)
    {
        if (card.Type != mediaType)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(card.FilePath) || !File.Exists(card.FilePath))
        {
            notes.Add($"{Label(card)}: its {noun} file is missing.");
            return;
        }

        if (reference is null)
        {
            notes.Add($"{Label(card)}: no linked {referenceNoun} card, so outputs are compared side by side and by vote only.");
        }

        inputs.Add(new ArenaInput(card.Id.ToString("N"), task, Label(card), Path.GetFileName(card.FilePath), card.FilePath, null, null, null,
            reference?.Text?.Trim(), reference?.Title, Sources(card, reference)));
    }

    private static void AddCodeHoles(ArenaCard card, int heldOutLines, List<ArenaInput> inputs, List<string> notes)
    {
        if (card.Type is not (CanvasItemType.Code or CanvasItemType.Markdown))
        {
            return;
        }

        IReadOnlyList<(int Line, string Prefix, string Middle, string Suffix)> holes = HoldOutLines(card.Text, heldOutLines);
        if (holes.Count == 0)
        {
            notes.Add($"{Label(card)}: too short to hold lines out (needs at least 3 non-blank lines).");
            return;
        }

        foreach ((int line, string prefix, string middle, string suffix) in holes)
        {
            string shown = prefix + "⟨ fill in ⟩" + suffix;
            inputs.Add(new ArenaInput($"{card.Id:N}#L{line}", ArenaTaskKind.FillInMiddle, $"{Label(card)} · line {line}", shown, null,
                prefix, suffix, card.CodeLanguage, middle, $"Held-out line{(heldOutLines == 1 ? "" : "s")} {line}", [card.Id]));
        }
    }

    private static IReadOnlyList<Guid> Sources(ArenaCard card, ArenaCard? reference) =>
        reference is null ? [card.Id] : [card.Id, reference.Id];

    private static string Label(ArenaCard card) =>
        string.IsNullOrWhiteSpace(card.Title) ? card.Type.ToString() : card.Title.Trim();

    private static bool IsReferenceWord(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string lowered = text.Trim().ToLowerInvariant();
        return ReferenceWords.Any(w => lowered.Contains(w, StringComparison.Ordinal));
    }

    [GeneratedRegex(@"^(?:q|question|س|سؤال)\s*\d*\s*[:：\-–.)]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionPrefix();

    [GeneratedRegex(@"^(?:a|answer|ج|جواب|الجواب)\s*\d*\s*[:：\-–.)]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerPrefix();
}
