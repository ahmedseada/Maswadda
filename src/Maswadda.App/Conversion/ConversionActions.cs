using System.Text;
using System.Windows.Controls;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Conversion;

/// <summary>
/// The conversion entries as action descriptors: "Convert to ▸", "Split into cards ▸" / "Combine N cards into ▸" for the
/// card context menu, and "Selected text to new card ▸" for note and code editors. Targets come from the conversion
/// registry with their status ("lossless", "drops 2 things") on the right, the live preview (or the reason a target is
/// greyed out) in the tooltip. Submenus are built when they open. Every conversion is one step of the pad's undo history.
/// </summary>
public static class ConversionActions
{
    public const string ConvertId = "convert.to";
    public const string SplitId = "convert.split";
    public const string CombineId = "convert.combine";
    public const string SelectionId = "convert.selection";

    // Sticky choices (remembered while the app runs).
    private static bool _connectPieces = true;
    private static bool _replaceSource;
    private static bool _keepOriginals;
    private static bool _moveSelection = true;
    private static bool _leaveLink = true;

    /// <summary>Convert / Split / Combine for the card the menu belongs to (and the rest of the selection).</summary>
    public static IEnumerable<ActionDescriptor> ForCard(BoardViewModel board, CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(card);
        if (board.Conversion is null)
        {
            yield break;
        }

        int count = board.SelectedCardsForConversion(card).Count;
        yield return new ActionDescriptor(ConvertId, count > 1 ? $"Convert {count} cards to" : "Convert to")
        {
            Group = ActionGroups.Convert,
            Order = 0,
            Placement = ActionPlacement.ContextMenu,
            ToolTip = "Turn the card into another element type: note, list, table, code, link, diagram…",
            LazyChildren = () => ConvertTargets(board, card)
        };

        if (count == 1)
        {
            yield return new ActionDescriptor(SplitId, "Split into cards")
            {
                Group = ActionGroups.Convert,
                Order = 10,
                Placement = ActionPlacement.ContextMenu,
                ToolTip = "Make one card per line, paragraph or item, laid out next to this card.",
                LazyChildren = () => SplitOptions(board, card)
            };
        }
        else
        {
            yield return new ActionDescriptor(CombineId, $"Combine {count} cards into")
            {
                Group = ActionGroups.Convert,
                Order = 10,
                Placement = ActionPlacement.ContextMenu,
                ToolTip = "Merge the selected cards into one list, table, tree or note, in reading order.",
                LazyChildren = () => CombineTargets(board)
            };
        }
    }

    /// <summary>"Selected text to new card ▸" plus its two options, for a note or code editor's context menu.</summary>
    public static IReadOnlyList<ActionDescriptor> ForSelection(BoardViewModel board, CanvasItemViewModel item, TextBox editor)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(editor);
        if (board.Conversion is null)
        {
            return [];
        }

        string fullText = editor.Text;
        int start = editor.SelectionStart;
        int length = editor.SelectionLength;
        string selected = editor.SelectedText;
        ActionDescriptor[] variable = board.NewVariable is null
            ? []
            :
            [
                new ActionDescriptor("variable.fromSelection", "Make a variable from the selection…",
                    new AsyncRelayCommand(() => board.MakeVariableFromSelectionAsync(item, fullText, start, length)))
                {
                    Group = ActionGroups.Convert,
                    IsEnabled = length > 0,
                    ToolTip = length > 0 ? "Keeps the selected text as a variable and puts {{name}} in its place." : "Select some text first."
                }
            ];
        ActionDescriptor[] quickWord = board.NewQuickWord is not { } save
            ? []
            :
            [
                new ActionDescriptor("variable.quickWord", "Save as quick word…", new AsyncRelayCommand(() => save(selected)))
                {
                    Group = ActionGroups.Convert,
                    IsEnabled = length > 0,
                    ToolTip = length > 0 ? "Gives the selected text a short word: typing it on a card offers the text." : "Select some text first."
                }
            ];
        return
        [
            .. variable,
            .. quickWord,
            new ActionDescriptor(SelectionId, "Selected text to new card")
            {
                Group = ActionGroups.Convert,
                IsEnabled = length > 0,
                ToolTip = length > 0
                    ? "Turn just the selected lines into a new card of the chosen type, placed next to this one."
                    : "Select some lines first.",
                LazyChildren = () =>
                {
                    CanvasItem card = board.SnapshotForConversion(item);
                    return Targets(board.Conversion.GetSelectionOptions(card, selected),
                        target => board.ConvertTextSelectionAsync(item, fullText, start, length, target, new SelectionOptions(_moveSelection, _leaveLink)));
                }
            },
            Sticky("convert.selection.move", "Move the text out of this card", "Removes the selected text from this card (otherwise it is copied).",
                () => _moveSelection, v => _moveSelection = v),
            Sticky("convert.selection.link", "Leave a ↗ link to the new card", "Leaves a \"↗ title\" line where the text was and connects the two cards.",
                () => _leaveLink, v => _leaveLink = v)
        ];
    }

    private static IReadOnlyList<ActionDescriptor> ConvertTargets(BoardViewModel board, CanvasItemViewModel clicked)
    {
        ElementConversionService conversion = board.Conversion!;
        IReadOnlyList<CanvasItem> cards = board.SelectedCardsForConversion(clicked);
        if (cards.Count == 1 && conversion.WhyNotConvertible(cards[0]) is { } blocked)
        {
            return [Disabled("convert.to.blocked", "Not available", blocked)];
        }

        // The other modes of the card's own element are on its switch.
        IEnumerable<ConversionOption> options = conversion.GetConvertOptions(cards).Where(o => cards.Count > 1 || !clicked.Definition.Modes.Contains(o.Target));
        return Targets(options, target => board.ConvertCardsAsync(target, clicked));
    }

    private static IReadOnlyList<ActionDescriptor> SplitOptions(BoardViewModel board, CanvasItemViewModel clicked)
    {
        ElementConversionService conversion = board.Conversion!;
        CanvasItem card = board.SnapshotForConversion(clicked);
        (SplitMode Mode, string Label)[] modes =
        [
            (SplitMode.Lines, "One card per line"),
            (SplitMode.Paragraphs, "One card per paragraph"),
            (SplitMode.Items, "One card per item (keeps sub-items)")
        ];

        var entries = new List<ActionDescriptor>();
        foreach ((SplitMode mode, string label) in modes)
        {
            SplitPreview preview = conversion.PreviewSplit(card, mode);
            entries.Add(new ActionDescriptor($"convert.split.{mode}", label,
                Run(() => board.SplitCardAsync(clicked, new SplitOptions(mode, null, _connectPieces, !_replaceSource))))
            {
                IsEnabled = preview.IsAvailable,
                Shortcut = preview.IsAvailable ? $"{preview.PieceCount} cards" : null,
                ToolTip = preview.IsAvailable
                    ? $"Makes {preview.PieceCount} cards{(_replaceSource ? " in place of this one." : " next to this one.")}\n"
                      + string.Join('\n', preview.PieceTitles.Take(6).Select(t => "• " + t))
                      + (preview.PieceCount > 6 ? $"\n… {preview.PieceCount - 6} more" : string.Empty)
                    : preview.Reason ?? "Nothing to split."
            });
        }

        bool linesAvailable = conversion.PreviewSplit(card, SplitMode.Lines).IsAvailable;
        entries.Add(new ActionDescriptor("convert.split.each", "Each line as")
        {
            Group = "Each",
            IsEnabled = linesAvailable,
            ToolTip = linesAvailable
                ? "Split by line and make every piece the chosen type (e.g. links → Link cards, steps → Flow shapes)."
                : "The card has a single line.",
            LazyChildren = () => Targets(conversion.GetSplitPieceOptions(card, SplitMode.Lines),
                target => board.SplitCardAsync(clicked, new SplitOptions(SplitMode.Lines, target, _connectPieces, !_replaceSource)))
        });
        entries.Add(Sticky("convert.split.connect", "Connect pieces to this card", "Draws a line from this card to every piece.",
            () => _connectPieces, v => _connectPieces = v) with { Group = "Options" });
        entries.Add(Sticky("convert.split.replace", "Replace this card", "The pieces take this card's place and its connection lines; otherwise it stays as their parent.",
            () => _replaceSource, v => _replaceSource = v) with { Group = "Options" });
        return entries;
    }

    private static IReadOnlyList<ActionDescriptor> CombineTargets(BoardViewModel board)
    {
        ElementConversionService conversion = board.Conversion!;
        IReadOnlyList<CanvasItem> cards = board.SelectedCardsForConversion();
        if (conversion.WhyNotCombinable(cards) is { } blocked)
        {
            return [Disabled("convert.combine.blocked", "Not available", blocked)];
        }

        List<ActionDescriptor> entries = Targets(conversion.GetCombineOptions(cards), target => board.CombineCardsAsync(target, _keepOriginals));
        entries.Add(Sticky("convert.combine.keep", "Keep the original cards", "Otherwise the originals are replaced and their connection lines move to the new card.",
            () => _keepOriginals, v => _keepOriginals = v) with { Group = "Options" });
        return entries;
    }

    /// <summary>One entry per element; an element with modes opens them.</summary>
    private static List<ActionDescriptor> Targets(IEnumerable<ConversionOption> options, Func<CanvasItemType, Task> run) =>
    [
        .. options
            .Select(o => (Option: o, Element: ElementRegistry.Default.Get(o.Target)))
            .GroupBy(t => t.Element.Modes.Count == 0 ? t.Option.Target : t.Element.Modes[0])
            .Select(g => g.First().Element.Modes.Count == 0
                ? Target(g.First().Option, () => run(g.Key))
                : new ActionDescriptor($"convert.element.{g.Key}", ElementRegistry.Default.Get(g.Key).DisplayName)
                {
                    IsEnabled = g.Any(t => t.Option.IsAvailable),
                    Children = [.. g.Select(t => Target(t.Option, () => run(t.Option.Target)).WithLabel(t.Element.ModeName))]
                })
    ];

    /// <summary>One target: status on the right, live preview (or the reason it is greyed out) in the tooltip.</summary>
    private static ActionDescriptor Target(ConversionOption option, Func<Task> run) =>
        new($"convert.target.{option.Target}", option.DisplayName, Run(run))
        {
            Shortcut = option.StatusLabel,
            IsEnabled = option.IsAvailable,
            ToolTip = option.IsAvailable ? Describe(option) : option.Reason ?? "Not available."
        };

    private static string Describe(ConversionOption option)
    {
        var text = new StringBuilder(option.Fidelity == ConversionFidelity.Lossless ? "Nothing is lost." : "Some things are dropped:");
        foreach (string loss in option.Losses)
        {
            text.Append("\n• ").Append(loss);
        }

        if (!string.IsNullOrWhiteSpace(option.Preview))
        {
            text.Append("\n\nPreview:\n").Append(option.Preview);
        }

        return text.ToString();
    }

    private static ActionDescriptor Sticky(string id, string label, string toolTip, Func<bool> get, Action<bool> set) =>
        new(id, label, new RelayCommand(() => set(!get())))
        {
            ToolTip = toolTip,
            IsChecked = get(),
            KeepsMenuOpen = true
        };

    private static ActionDescriptor Disabled(string id, string label, string reason) =>
        new(id, label) { IsEnabled = false, ToolTip = reason };

    private static AsyncRelayCommand Run(Func<Task> run) => new(run);
}
