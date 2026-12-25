using System.Text.RegularExpressions;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>What a conversion command asks for.</summary>
public enum ConversionCommandKind
{
    Convert = 0,
    Split = 1,
    Combine = 2,
    UndoConversion = 3
}

/// <summary>A parsed conversion command ("convert to task list", "split into lines", "combine into a table").</summary>
public sealed record ConversionCommand(ConversionCommandKind Kind, CanvasItemType? Target = null, SplitMode SplitMode = SplitMode.Lines);

/// <summary>A command for Quick Open / the command palette: its label and the phrase that runs it.</summary>
public sealed record ConversionCommandEntry(string Label, string Phrase, ConversionCommand Command);

/// <summary>
/// The conversion commands as text, for Quick Open "commands" and voice: <see cref="Entries"/> lists them and
/// <see cref="TryParse"/> understands spoken or typed phrases.
/// </summary>
// WAVE2-MERGE: B1 — list Entries as Quick Open commands (run them on the selected card(s) through
// BoardViewModel.RunConversionCommandAsync). M1 — route recognised voice phrases ("convert to task list", "split this
// into cards", "combine into a table", "undo conversion") through TryParse to the same method.
public static partial class ConversionCommands
{
    private static readonly Dictionary<string, CanvasItemType> TypeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["note"] = CanvasItemType.Text, ["text"] = CanvasItemType.Text, ["text note"] = CanvasItemType.Text,
        ["code"] = CanvasItemType.Code, ["code block"] = CanvasItemType.Code, ["snippet"] = CanvasItemType.Code,
        ["bullet list"] = CanvasItemType.BulletList, ["bullets"] = CanvasItemType.BulletList, ["bullet points"] = CanvasItemType.BulletList, ["list"] = CanvasItemType.BulletList,
        ["task list"] = CanvasItemType.TaskList, ["tasks"] = CanvasItemType.TaskList, ["to do list"] = CanvasItemType.TaskList, ["todo list"] = CanvasItemType.TaskList, ["checklist"] = CanvasItemType.TaskList, ["to-do list"] = CanvasItemType.TaskList,
        ["tree"] = CanvasItemType.TreeView, ["tree view"] = CanvasItemType.TreeView, ["outline"] = CanvasItemType.TreeView,
        ["table"] = CanvasItemType.Table, ["grid"] = CanvasItemType.Table, ["spreadsheet"] = CanvasItemType.Table,
        ["link"] = CanvasItemType.Link, ["links"] = CanvasItemType.Link, ["link card"] = CanvasItemType.Link,
        ["qr code"] = CanvasItemType.QrCode, ["qr"] = CanvasItemType.QrCode,
        ["mermaid"] = CanvasItemType.Mermaid, ["diagram"] = CanvasItemType.Mermaid, ["mind map"] = CanvasItemType.Mermaid, ["mindmap"] = CanvasItemType.Mermaid,
        ["latex"] = CanvasItemType.Latex, ["formula"] = CanvasItemType.Latex, ["equation"] = CanvasItemType.Latex,
        ["data viewer"] = CanvasItemType.DataViewer, ["json"] = CanvasItemType.DataViewer, ["yaml"] = CanvasItemType.DataViewer,
        ["text diff"] = CanvasItemType.TextDiff, ["diff"] = CanvasItemType.TextDiff, ["comparison"] = CanvasItemType.TextDiff,
        ["decision matrix"] = CanvasItemType.DecisionMatrix, ["matrix"] = CanvasItemType.DecisionMatrix,
        ["frame"] = CanvasItemType.Frame, ["section"] = CanvasItemType.Frame,
        ["flow shape"] = CanvasItemType.FlowShape, ["shape"] = CanvasItemType.FlowShape, ["flowchart step"] = CanvasItemType.FlowShape,
        ["reminder"] = CanvasItemType.Reminder, ["reminders"] = CanvasItemType.Reminder,
        ["calendar"] = CanvasItemType.Calendar, ["agenda"] = CanvasItemType.Agenda,
        ["timer"] = CanvasItemType.Timer, ["countdown"] = CanvasItemType.Timer,
        ["counter"] = CanvasItemType.Counter,
        ["colour palette"] = CanvasItemType.ColorPalette, ["color palette"] = CanvasItemType.ColorPalette, ["palette"] = CanvasItemType.ColorPalette,
        ["contact"] = CanvasItemType.Contact, ["contact card"] = CanvasItemType.Contact,
        ["secret"] = CanvasItemType.Secret, ["password"] = CanvasItemType.Secret
    };

    /// <summary>Every conversion command, labelled for Quick Open.</summary>
    public static IReadOnlyList<ConversionCommandEntry> Entries(ElementConversionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var entries = registry.Targets
            .Select(a => new ConversionCommandEntry($"Convert card to {a.DisplayName}", $"convert to {SpokenName(a)}", new ConversionCommand(ConversionCommandKind.Convert, a.Type)))
            .ToList();
        entries.Add(new ConversionCommandEntry("Split card into one card per line", "split into lines", new ConversionCommand(ConversionCommandKind.Split, null, SplitMode.Lines)));
        entries.Add(new ConversionCommandEntry("Split card into one card per paragraph", "split into paragraphs", new ConversionCommand(ConversionCommandKind.Split, null, SplitMode.Paragraphs)));
        entries.Add(new ConversionCommandEntry("Split card into one card per item", "split into items", new ConversionCommand(ConversionCommandKind.Split, null, SplitMode.Items)));
        entries.AddRange(registry.Targets
            .Where(a => a.Shape is ContentShape.Outline or ContentShape.Table or ContentShape.Text)
            .Select(a => new ConversionCommandEntry($"Combine selected cards into {a.DisplayName}", $"combine into {SpokenName(a)}", new ConversionCommand(ConversionCommandKind.Combine, a.Type))));
        entries.Add(new ConversionCommandEntry("Undo last conversion", "undo conversion", new ConversionCommand(ConversionCommandKind.UndoConversion)));
        return entries;
    }

    /// <summary>
    /// Understands "convert (this) to a task list", "make it a table", "turn into bullets", "split (this) into cards / lines
    /// / paragraphs / items", "split into tasks", "combine (these) into a table", "merge into a list", "undo conversion".
    /// </summary>
    public static bool TryParse(string? phrase, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ConversionCommand? command)
    {
        command = null;
        string text = Normalize(phrase);
        if (text.Length == 0)
        {
            return false;
        }

        if (text is "undo conversion" or "undo convert" or "undo the conversion" or "undo split" or "undo combine")
        {
            command = new ConversionCommand(ConversionCommandKind.UndoConversion);
            return true;
        }

        Match split = SplitPhrase().Match(text);
        if (split.Success)
        {
            string what = split.Groups["what"].Value;
            SplitMode mode = what.StartsWith("paragraph", StringComparison.Ordinal) ? SplitMode.Paragraphs
                : what.StartsWith("item", StringComparison.Ordinal) || what.StartsWith("section", StringComparison.Ordinal) ? SplitMode.Items
                : SplitMode.Lines;
            CanvasItemType? pieceType = TypeWords.TryGetValue(what, out CanvasItemType t) && what is not ("list" or "text") ? Singular(t) : null;
            command = new ConversionCommand(ConversionCommandKind.Split, pieceType, mode);
            return true;
        }

        Match combine = CombinePhrase().Match(text);
        if (combine.Success && TypeWords.TryGetValue(combine.Groups["type"].Value, out CanvasItemType combined))
        {
            command = new ConversionCommand(ConversionCommandKind.Combine, combined);
            return true;
        }

        Match convert = ConvertPhrase().Match(text);
        if (convert.Success && TypeWords.TryGetValue(convert.Groups["type"].Value, out CanvasItemType target))
        {
            command = new ConversionCommand(ConversionCommandKind.Convert, target);
            return true;
        }

        return false;
    }

    /// <summary>The first spoken word for the type ("task list", "qr code", "data viewer").</summary>
    private static string SpokenName(IElementContentAdapter adapter) =>
        TypeWords.FirstOrDefault(p => p.Value == adapter.Type).Key ?? adapter.DisplayName.ToLowerInvariant();

    /// <summary>"split into tasks" means one task card per line, not one task list: list words map to their single form.</summary>
    private static CanvasItemType Singular(CanvasItemType type) => type switch
    {
        CanvasItemType.TaskList => CanvasItemType.Text,
        CanvasItemType.BulletList => CanvasItemType.Text,
        _ => type
    };

    private static string Normalize(string? phrase) =>
        WhiteSpace().Replace((phrase ?? string.Empty).Trim().TrimEnd('.', '!', '?').ToLowerInvariant(), " ");

    [GeneratedRegex(@"^(?:please\s+)?(?:split|break)(?:\s+(?:this|it|the card|card))?(?:\s+(?:up|apart))?(?:\s+(?:into|in|by)(?:\s+(?:one card per|a card per|separate|individual))?\s+(?<what>[\w\s-]+?))?(?:\s+cards?)?$")]
    private static partial Regex SplitPhrase();

    [GeneratedRegex(@"^(?:please\s+)?(?:combine|merge|join)(?:\s+(?:these|them|the cards|cards|selected|the selection|selection))?(?:\s+cards)?\s+(?:into|to|as)\s+(?:an?\s+|one\s+)?(?<type>[\w\s-]+?)$")]
    private static partial Regex CombinePhrase();

    [GeneratedRegex(@"^(?:please\s+)?(?:convert|turn|change|make)(?:\s+(?:this|it|the card|card|these|them))?(?:\s+(?:into|to|as|a|an))*\s+(?:an?\s+)?(?<type>[\w\s-]+?)$")]
    private static partial Regex ConvertPhrase();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}
