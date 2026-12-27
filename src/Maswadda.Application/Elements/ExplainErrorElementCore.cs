using System.Text.RegularExpressions;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Services;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of an Explain Error card.</summary>
public sealed record ExplainErrorElementData
{
    public string ErrorText { get; init; } = string.Empty;

    /// <summary>What the model wrote about <see cref="ErrorText"/>.</summary>
    public string Answer { get; init; } = string.Empty;

    /// <summary>The user stopped the answer before its end.</summary>
    public bool IsStopped { get; init; }

    /// <summary>The language of the answer; null: Arabic when a line of the text is.</summary>
    public bool? InArabic { get; init; }

    /// <summary>The installed model of this card; null for the one from Settings.</summary>
    public string? ModelPath { get; init; }

    public string? ModelName { get; init; }
}

/// <summary>A file of this PC that an error names.</summary>
public sealed record ErrorPlace(string Path, int? Line)
{
    public string Label => Line is { } line ? $"{System.IO.Path.GetFileName(Path)}, line {line}" : System.IO.Path.GetFileName(Path);
}

/// <summary>An error and what a model says about it.</summary>
public sealed partial class ExplainErrorElementCore : ElementCoreBase<ExplainErrorElementData>
{
    /// <summary>A longer text keeps its beginning and its end, where the error is named.</summary>
    public const int MaxError = 20_000;

    private const int MaxAnswer = 20_000;
    private const int MaxPlaces = 3;

    public ExplainErrorElementCore(ExplainErrorElementData? data = null)
        : base(data ?? new ExplainErrorElementData())
    {
        string answer = Data.Answer ?? string.Empty;
        Data = Data with
        {
            ErrorText = Shorten(Data.ErrorText ?? string.Empty),
            Answer = answer.Length > MaxAnswer ? answer[..MaxAnswer] : answer,
            ModelPath = string.IsNullOrWhiteSpace(Data.ModelPath) ? null : Data.ModelPath
        };
    }

    /// <summary>Loads stored content; text that is not a card's data is taken as the error.</summary>
    public static ExplainErrorElementCore Load(string? stored) =>
        new(LoadData(stored, () => new ExplainErrorElementData(), text => new ExplainErrorElementData { ErrorText = text }));

    public bool HasError => !string.IsNullOrWhiteSpace(Data.ErrorText);

    public bool HasAnswer => Data.Answer.Length > 0;

    /// <summary>The names in an error are nearly always Latin, so one Arabic line (the user's question) is enough.</summary>
    public bool AnswersInArabic => Data.InArabic ?? Data.ErrorText.Split('\n').Any(ScriptDriftGuard.IsPrimarilyArabic);

    /// <summary>What the user typed. The answer stays until there is a new one.</summary>
    public void SetError(string? text) => Data = Data with { ErrorText = Shorten(text ?? string.Empty) };

    /// <summary>Another error: the old answer was not about it.</summary>
    public void Replace(string text) => Data = Data with { ErrorText = Shorten(text), Answer = string.Empty, IsStopped = false };

    public void SetAnswer(string answer, bool isStopped = false) => Data = Data with { Answer = answer, IsStopped = isStopped };

    public void SetLanguage(bool? inArabic) => Data = Data with { InArabic = inArabic };

    public void SetModel(string? path, string? name) => Data = Data with { ModelPath = path, ModelName = name };

    /// <summary>The stored text of a cleared card: the model and the language are choices, not content.</summary>
    public string Emptied() => ElementJson.Serialize(new ExplainErrorElementData { InArabic = Data.InArabic, ModelPath = Data.ModelPath, ModelName = Data.ModelName });

    public override string ToPlainText() => string.Join("\n\n", new[] { Data.ErrorText.Trim(), Data.Answer.Trim() }.Where(s => s.Length > 0));

    public override string ToMarkdown(string title) =>
        MarkdownBlocks.Heading(title) + (HasError ? MarkdownBlocks.Fence(Data.ErrorText.Trim()) : string.Empty) + (HasAnswer ? "\n" + Data.Answer.Trim() + "\n" : string.Empty);

    /// <summary>
    /// The files the error names by their whole path on a drive with a letter, the failing one first. A network path is left out:
    /// only to look for it would sign in at a computer that the pasted text names.
    /// </summary>
    public static IReadOnlyList<ErrorPlace> PlacesIn(string text) =>
    [
        .. StackTraceParser.Parse(text).SelectMany(e => e.Frames.Where(f => !f.IsExternal))
            .Where(f => f.FilePath is { } path && OnADrive().IsMatch(path))
            .Select(f => new ErrorPlace(f.FilePath!.Replace('/', '\\'), f.Line))
            .DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .Take(MaxPlaces)
    ];

    private static string Shorten(string text) =>
        text.Length <= MaxError ? text : $"{text[..(MaxError / 2)]}\n[…]\n{text[^((MaxError / 2) - 5)..]}";

    [GeneratedRegex(@"^[A-Za-z]:[\\/][^\\/:*?""<>|]", RegexOptions.CultureInvariant)]
    private static partial Regex OnADrive();
}
