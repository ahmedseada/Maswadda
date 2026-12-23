using Maswadda.Application.Models;

namespace Maswadda.Application.Arena;

/// <summary>Names of the scores the arena reports (computed by <see cref="Ports.ITextMetricsPort"/>).</summary>
public static class ArenaMetricNames
{
    /// <summary>Idrak's "exact": the whole answer equals the reference (case, spacing and final punctuation ignored).</summary>
    public const string ExactMatch = "exact";

    /// <summary>Idrak's "f1": SQuAD word-overlap F1 of answer and reference.</summary>
    public const string WordF1 = "f1";

    /// <summary>Idrak's "wer": word error rate (edit distance over the reference's words).</summary>
    public const string WordErrorRate = "wer";

    /// <summary>Idrak's "cer": character error rate (edit distance over the reference's characters).</summary>
    public const string CharacterErrorRate = "cer";

    /// <summary>FIM: the filled-in lines equal the held-out lines (each line's outer white space ignored).</summary>
    public const string FimExact = "fim_exact";

    /// <summary>FIM: the share of held-out lines reproduced, in order, at the start of the completion.</summary>
    public const string FimLinePrefix = "fim_prefix";
}

/// <summary>A score's display facts.</summary>
public sealed record ArenaMetricInfo(string Name, string Label, bool LowerIsBetter, string Tooltip)
{
    public string Arrow => LowerIsBetter ? "↓" : "↑";
}

/// <summary>What a task needs, what it scores and which model slot its winner is bound to.</summary>
/// <param name="Kind">The task.</param>
/// <param name="DisplayName">Name in the task picker.</param>
/// <param name="CardHint">What cards to select, shown under the picker.</param>
/// <param name="Metrics">Automatic scores (empty: blind vote only, unless a reference is linked).</param>
/// <param name="ModelSlot">The <see cref="ModelSlotBindings"/> slot "Use this model" sets.</param>
/// <param name="SlotLabel">The slot as the user knows it.</param>
public sealed record ArenaTaskInfo(
    ArenaTaskKind Kind,
    string DisplayName,
    string CardHint,
    IReadOnlyList<ArenaMetricInfo> Metrics,
    string ModelSlot,
    string SlotLabel)
{
    /// <summary>The score the leaderboard ranks by (null: ranked by blind-vote win rate).</summary>
    public ArenaMetricInfo? PrimaryMetric => Metrics.Count > 0 ? Metrics[0] : null;

    public override string ToString() => DisplayName;
}

/// <summary>The arena's tasks (L4.10).</summary>
public static class ArenaTaskCatalog
{
    private static readonly ArenaMetricInfo Exact = new(ArenaMetricNames.ExactMatch, "Exact", false,
        "Exact match: 1 when the whole answer equals the reference (case, spacing and a final '.', '!' or '?' ignored).");

    private static readonly ArenaMetricInfo F1 = new(ArenaMetricNames.WordF1, "F1", false,
        "Word F1: the overlap of the answer's and the reference's words, from 0 to 1.");

    private static readonly ArenaMetricInfo Wer = new(ArenaMetricNames.WordErrorRate, "WER", true,
        "Word error rate: word edits needed to turn the output into the reference, over the reference's words. Lower is better.");

    private static readonly ArenaMetricInfo Cer = new(ArenaMetricNames.CharacterErrorRate, "CER", true,
        "Character error rate: character edits needed to turn the output into the reference, over its characters. Lower is better.");

    private static readonly ArenaMetricInfo FimExact = new(ArenaMetricNames.FimExact, "Exact", false,
        "1 when the completion equals the held-out lines (each line's leading and trailing spaces ignored).");

    private static readonly ArenaMetricInfo FimPrefix = new(ArenaMetricNames.FimLinePrefix, "Line prefix", false,
        "The share of held-out lines the completion reproduces, in order, from its start.");

    public static IReadOnlyList<ArenaTaskInfo> All { get; } =
    [
        new(ArenaTaskKind.Chat, "Chat / rewrite / summarize",
            "Select text cards. Each card is sent with the instruction below. Judge with the blind vote; link a card titled \"Reference\" to also score word F1.",
            [], ModelSlotBindings.Chat, "Chat model"),
        new(ArenaTaskKind.QuestionAnswer, "Questions & answers (Exact, F1)",
            "Select cards written as \"Q: … / A: …\" (or a question card linked to an answer card). The answer is the reference.",
            [F1, Exact], ModelSlotBindings.Chat, "Chat model"),
        new(ArenaTaskKind.Transcription, "Transcription (WER, CER)",
            "Select audio cards. Link each to a text card titled \"Transcript\" or \"Reference\" to score WER and CER.",
            [Wer, Cer], ModelSlotBindings.Speech, "Speech model"),
        new(ArenaTaskKind.Ocr, "OCR (CER)",
            "Select image cards. Link each to a text card titled \"Ground truth\" or \"Reference\" to score CER.",
            [Cer, Wer], ModelSlotBindings.Vision, "Vision (OCR) model"),
        new(ArenaTaskKind.FillInMiddle, "Code completion, FIM (Exact, line prefix)",
            "Select code cards. Lines are held out of each card and every model fills them back in.",
            [FimExact, FimPrefix], ModelSlotBindings.Coder, "Coder model")
    ];

    public static ArenaTaskInfo Get(ArenaTaskKind kind) => All.First(t => t.Kind == kind);

    /// <summary>The metric facts for <paramref name="name"/> (null for an unknown name).</summary>
    public static ArenaMetricInfo? FindMetric(string name) =>
        All.SelectMany(t => t.Metrics).FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
}
