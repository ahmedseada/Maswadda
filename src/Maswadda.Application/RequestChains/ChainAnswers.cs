using System.Globalization;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;

namespace Maswadda.Application.RequestChains;

/// <summary>One line of a shown answer.</summary>
/// <param name="Path">Its place for <see cref="ChainKeep.Path"/>.</param>
/// <param name="Value">The value as it may be shown.</param>
/// <param name="CanKeep">One value, so a click can keep it.</param>
/// <param name="KeptAs">The name it is kept under; null when it is not.</param>
public sealed record ChainAnswerLine(ChainSource From, string Path, string Label, string Value, DataNodeKind? Kind, int Depth, bool CanKeep, string? KeptAs);

/// <summary>Reads values from answers, checks them, and lists them without secrets.</summary>
public static class ChainAnswers
{
    /// <summary>More lines help nobody; a value further down can still be named by its path.</summary>
    public const int MaxLines = 5_000;

    /// <summary>As much as a variable can hold.</summary>
    public const int MaxValue = 20_000;

    private const int MaxShownValue = 300;

    /// <summary>The lines of an answer: its status, its body and its headers.</summary>
    public static IReadOnlyList<ChainAnswerLine> Lines(ApiAnswer answer, ChainStep step, ChainMemory memory)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(memory);
        List<ChainAnswerLine> lines = [new(ChainSource.Status, string.Empty, "status", answer.Status.ToString(CultureInfo.InvariantCulture), DataNodeKind.Number, 0, true, NameOf(ChainSource.Status, string.Empty))];
        if (answer.IsJson && DataDocumentParser.Parse(answer.Body, DataFormat.Json).Root is { } root)
        {
            foreach (DataTreeRow row in DataTree.Flatten(root).Skip(root.IsContainer ? 1 : 0).Take(MaxLines))
            {
                DataNode node = row.Node;
                string? kept = node.IsContainer ? null : NameOf(ChainSource.Body, node.Path);
                string value = node.IsContainer ? node.ValuePreview
                    : kept is not null || ApiRequestRules.IsSecretName(node.Key) ? ChainMemory.Hidden
                    : Shorten(memory.Mask(node.Scalar));
                lines.Add(new ChainAnswerLine(ChainSource.Body, node.Path, memory.Mask(node.Label), value, node.Kind, row.Depth - (root.IsContainer ? 1 : 0), node.Kind is not (DataNodeKind.Object or DataNodeKind.Array or DataNodeKind.Null), kept));
            }
        }
        else if (answer.Body is { Length: > 0 } body)
        {
            lines.AddRange(memory.Mask(body).Split('\n').Take(MaxLines).Select(l => new ChainAnswerLine(ChainSource.Body, string.Empty, string.Empty, Shorten(l), null, 0, false, null)));
        }

        lines.AddRange(answer.Headers.Select(h =>
        {
            string? kept = NameOf(ChainSource.Header, h.Name);
            return new ChainAnswerLine(ChainSource.Header, h.Name, h.Name, kept is not null || ApiRequestRules.IsSecretName(h.Name) ? ChainMemory.Hidden : Shorten(memory.Mask(h.Value)), null, 0, true, kept);
        }));
        return lines;

        string? NameOf(ChainSource from, string path) =>
            step.Keep.FirstOrDefault(k => k.From == from && (from == ChainSource.Status || k.Path.Equals(path, from == ChainSource.Header ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))?.Name;
    }

    /// <summary>The value to keep, or null with the reason.</summary>
    public static (ChainValue? Value, string? Problem) Read(ApiAnswer answer, ChainKeep keep)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(keep);
        switch (keep.From)
        {
            case ChainSource.Status:
                return (new ChainValue(answer.Status.ToString(CultureInfo.InvariantCulture), isSecret: false, isText: false), null);
            case ChainSource.Header:
                return answer.Headers.FirstOrDefault(h => h.Name.Equals(keep.Path, StringComparison.OrdinalIgnoreCase)) is { } header
                    ? (new ChainValue(header.Value, isSecret: true), null)
                    : (null, $"The answer has no header {keep.Path}.");
            default:
                (DataNode? node, string? problem) = Find(answer, keep.Path);
                return node is null ? (null, problem)
                    : node.Scalar!.Length > MaxValue ? (null, $"The value at {ChainRules.ShortPath(keep.Path)} is longer than {MaxValue:N0} characters.")
                    : (new ChainValue(node.Scalar, isSecret: true, node.Kind == DataNodeKind.String), null);
        }
    }

    /// <summary>What an answer does not fulfil; null when every check of the step passes. It names no secret.</summary>
    /// <param name="expected">The checked value with its variables filled in.</param>
    /// <param name="shownExpected">The same to show.</param>
    internal static string? Check(ApiAnswer answer, ChainStep step, string expected, string shownExpected, ChainMemory memory)
    {
        string status = $"{answer.Status} {answer.Reason}".Trim();
        if (!IsGood(answer.Status, step))
        {
            return step.Status.Length == 0 ? status : $"The status is {status}, not {step.Status}.";
        }

        if (step.Path.Length > 0)
        {
            (DataNode? node, string? problem) = Find(answer, step.Path);
            if (node is null)
            {
                return problem;
            }

            if (expected.Length > 0 && node.Scalar != expected)
            {
                string found = ApiRequestRules.IsSecretName(node.Key) ? ChainMemory.Hidden : Shorten(memory.Mask(node.Scalar));
                return $"{ChainRules.ShortPath(step.Path)} is “{found}”, not “{Shorten(shownExpected)}”.";
            }
        }

        return step.Milliseconds > 0 && answer.Milliseconds > step.Milliseconds ? $"It took {answer.Milliseconds:N0} ms, more than {step.Milliseconds:N0} ms." : null;
    }

    /// <summary>The status alone; the other checks of the step can still fail.</summary>
    internal static bool IsGood(int status, ChainStep step) => step.Status.Length == 0 ? status < 400 : FitsStatus(status, step.Status);

    /// <summary>"200", "2xx", "200-204" and several of them with commas or spaces.</summary>
    public static bool FitsStatus(int status, string wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        return Parts(wanted).Any(part => RangeOf(part) is var (from, to) && status >= from && status <= to);
    }

    public static bool IsStatus(string wanted) => string.IsNullOrWhiteSpace(wanted) || Parts(wanted).All(p => RangeOf(p) is not null);

    private static string[] Parts(string wanted) => wanted.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);

    private static (int From, int To)? RangeOf(string part)
    {
        if (part.Length == 3 && char.IsAsciiDigit(part[0]) && part[1..].Equals("xx", StringComparison.OrdinalIgnoreCase))
        {
            int first = (part[0] - '0') * 100;
            return (first, first + 99);
        }

        string[] ends = part.Split('-');
        return ends.Length is 1 or 2 && int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out int from) && int.TryParse(ends[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int to)
            && from is >= 100 and <= 999 && to >= from && to <= 999 ? (from, to) : null;
    }

    private static (DataNode? Node, string? Problem) Find(ApiAnswer answer, string path)
    {
        string shown = ChainRules.ShortPath(path);
        if (answer.IsCut)
        {
            return (null, "The answer is too long to read a value from it.");
        }

        if (!answer.IsJson || DataDocumentParser.Parse(answer.Body, DataFormat.Json).Root is not { } root)
        {
            return (null, $"The answer is not JSON, so there is no {shown}.");
        }

        return DataTree.Descendants(root).FirstOrDefault(n => n.Path == path) switch
        {
            null or { Kind: DataNodeKind.Null } => (null, $"The answer has no {shown}."),
            { IsContainer: true } => (null, $"{shown} is not one value."),
            var node => (node, null)
        };
    }

    private static string Shorten(string? text) => text is null ? string.Empty : text.Length <= MaxShownValue ? text : text[..MaxShownValue] + "…";
}
