using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Conversion;

/// <summary>
/// Builds the conversion menus — "Convert to ▸", "Split into cards ▸", "Combine N cards into ▸", "Undo conversion" and
/// the editor's "Selected text to new card ▸" — from the element conversion registry, with live previews in tooltips and
/// greyed-out entries that say why.
/// </summary>
// WAVE2-MERGE: B1 — when F's action descriptors land, expose these entries as descriptors (group "Convert", placement:
// card context menu + popover "More ▸", command palette) instead of injecting MenuItems; the Fill* methods below hold the
// logic to keep.
public static class ConvertMenuBuilder
{
    /// <summary>Marks items this builder added, so they can be replaced on the next opening.</summary>
    public const string InjectedTag = "maswadda-convert";

    // Sticky choices (remembered while the app runs).
    private static bool _connectPieces = true;
    private static bool _replaceSource;
    private static bool _keepOriginals;
    private static bool _moveSelection = true;
    private static bool _leaveLink = true;

    /// <summary>Entries for a card's context menu (a leading separator included).</summary>
    public static IReadOnlyList<Control> BuildCardEntries(BoardViewModel board, CanvasItemViewModel clicked)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(clicked);
        var entries = new List<Control> { new Separator { Tag = InjectedTag } };
        if (board.Conversion is null)
        {
            return [];
        }

        int count = board.SelectedCardsForConversion(clicked).Count;
        entries.Add(LazySubmenu(
            count > 1 ? $"Convert {count} cards to" : "Convert to",
            "Turn the card into another element type: note, bullet or task list, tree, table, code, link, diagram…",
            menu => FillConvert(menu, board, clicked)));

        if (count == 1)
        {
            entries.Add(LazySubmenu(
                "Split into cards",
                "Make one card per line, paragraph or item, laid out next to this card.",
                menu => FillSplit(menu, board, clicked)));
        }
        else
        {
            entries.Add(LazySubmenu(
                $"Combine {count} cards into",
                "Merge the selected cards into one list, table, tree or note, in reading order.",
                menu => FillCombine(menu, board)));
        }

        if (board.CanUndoConversion)
        {
            entries.Add(ActionItem($"Undo conversion: {board.LastConversionLabel}", "Reverts the last convert, split or combine on this pad in one step.", board.UndoLastConversionAsync));
        }

        return entries;
    }

    /// <summary>Entries for a note/code editor's context menu: the selected text as a new card, plus its two options.</summary>
    public static IReadOnlyList<Control> BuildSelectionEntries(BoardViewModel board, CanvasItemViewModel item, TextBox editor)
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
        MenuItem submenu = LazySubmenu(
            "Selected text to new card",
            "Turn just the selected lines into a new card of the chosen type, placed next to this one.",
            menu =>
            {
                CanvasItem card = board.SnapshotForConversion(item);
                foreach (ConversionOption option in board.Conversion.GetSelectionOptions(card, selected))
                {
                    menu.Items.Add(OptionItem(option, () => board.ConvertTextSelectionAsync(item, fullText, start, length, option.Target,
                        new SelectionOptions(_moveSelection, _leaveLink))));
                }
            });
        if (length == 0)
        {
            Disable(submenu, "Select some lines first.");
        }

        return
        [
            new Separator { Tag = InjectedTag },
            submenu,
            Check("Move the text out of this card", "Removes the selected text from this card (otherwise it is copied).", _moveSelection, v => _moveSelection = v),
            Check("Leave a ↗ link to the new card", "Leaves a \"↗ title\" line where the text was and connects the two cards.", _leaveLink, v => _leaveLink = v)
        ];
    }

    private static void FillConvert(MenuItem menu, BoardViewModel board, CanvasItemViewModel clicked)
    {
        ElementConversionService conversion = board.Conversion!;
        IReadOnlyList<CanvasItem> cards = board.SelectedCardsForConversion(clicked);
        if (cards.Count == 1 && conversion.WhyNotConvertible(cards[0]) is { } blocked)
        {
            menu.Items.Add(Disabled("Not available", blocked));
            return;
        }

        foreach (ConversionOption option in conversion.GetConvertOptions(cards))
        {
            menu.Items.Add(OptionItem(option, () => board.ConvertCardsAsync(option.Target, clicked)));
        }
    }

    private static void FillSplit(MenuItem menu, BoardViewModel board, CanvasItemViewModel clicked)
    {
        ElementConversionService conversion = board.Conversion!;
        CanvasItem card = board.SnapshotForConversion(clicked);
        (SplitMode Mode, string Label)[] modes =
        [
            (SplitMode.Lines, "One card per line"),
            (SplitMode.Paragraphs, "One card per paragraph"),
            (SplitMode.Items, "One card per item (keeps sub-items)")
        ];
        foreach ((SplitMode mode, string label) in modes)
        {
            SplitPreview preview = conversion.PreviewSplit(card, mode);
            MenuItem item = ActionItem(label, null, () => board.SplitCardAsync(clicked, new SplitOptions(mode, null, _connectPieces, !_replaceSource)));
            if (preview.IsAvailable)
            {
                item.InputGestureText = $"{preview.PieceCount} cards";
                item.ToolTip = Tip(
                    $"Makes {preview.PieceCount} cards" + (_replaceSource ? " in place of this one." : " next to this one."),
                    [],
                    string.Join('\n', preview.PieceTitles.Take(6).Select(t => "• " + t)) + (preview.PieceCount > 6 ? $"\n… {preview.PieceCount - 6} more" : string.Empty));
            }
            else
            {
                Disable(item, preview.Reason ?? "Nothing to split.");
            }

            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        MenuItem each = LazySubmenu("Each line as", "Split by line and make every piece the chosen type (e.g. links → Link cards, steps → Flow shapes).", sub =>
        {
            foreach (ConversionOption option in conversion.GetSplitPieceOptions(card, SplitMode.Lines))
            {
                sub.Items.Add(OptionItem(option, () => board.SplitCardAsync(clicked, new SplitOptions(SplitMode.Lines, option.Target, _connectPieces, !_replaceSource))));
            }
        });
        if (!conversion.PreviewSplit(card, SplitMode.Lines).IsAvailable)
        {
            Disable(each, "The card has a single line.");
        }

        menu.Items.Add(each);
        menu.Items.Add(new Separator());
        menu.Items.Add(Check("Connect pieces to this card", "Draws a line from this card to every piece.", _connectPieces, v => _connectPieces = v));
        menu.Items.Add(Check("Replace this card", "The pieces take this card's place and its connection lines; otherwise it stays as their parent.", _replaceSource, v => _replaceSource = v));
    }

    private static void FillCombine(MenuItem menu, BoardViewModel board)
    {
        ElementConversionService conversion = board.Conversion!;
        IReadOnlyList<CanvasItem> cards = board.SelectedCardsForConversion();
        if (conversion.WhyNotCombinable(cards) is { } blocked)
        {
            menu.Items.Add(Disabled("Not available", blocked));
            return;
        }

        foreach (ConversionOption option in conversion.GetCombineOptions(cards))
        {
            menu.Items.Add(OptionItem(option, () => board.CombineCardsAsync(option.Target, _keepOriginals)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Check("Keep the original cards", "Otherwise the originals are replaced and their connection lines move to the new card.", _keepOriginals, v => _keepOriginals = v));
    }

    /// <summary>A menu entry for one target: status on the right, live preview (or the reason it is greyed out) in the tooltip.</summary>
    private static MenuItem OptionItem(ConversionOption option, Func<Task> run)
    {
        MenuItem item = ActionItem(option.DisplayName, null, run);
        item.InputGestureText = option.StatusLabel;
        if (!option.IsAvailable)
        {
            Disable(item, option.Reason ?? "Not available.");
            return item;
        }

        string status = option.Fidelity == ConversionFidelity.Lossless ? "Nothing is lost." : "Some things are dropped:";
        item.ToolTip = Tip(status, option.Losses, option.Preview);
        return item;
    }

    private static MenuItem LazySubmenu(string header, string tooltip, Action<MenuItem> fill)
    {
        var item = new MenuItem { Header = header, ToolTip = tooltip, Tag = InjectedTag };
        item.Items.Add(new MenuItem { Header = "…", IsEnabled = false });
        item.SubmenuOpened += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, item))
            {
                return;
            }

            item.Items.Clear();
            try
            {
                fill(item);
            }
            catch (Exception ex)
            {
                item.Items.Add(Disabled("Not available", ex.Message));
            }

            if (item.Items.Count == 0)
            {
                item.Items.Add(Disabled("Nothing to offer", "No conversion fits this card."));
            }
        };
        return item;
    }

    private static MenuItem ActionItem(string header, string? tooltip, Func<Task> run)
    {
        var item = new MenuItem { Header = header, Tag = InjectedTag };
        if (tooltip is not null)
        {
            item.ToolTip = tooltip;
        }

        item.Click += async (_, e) =>
        {
            e.Handled = true;
            await run();
        };
        return item;
    }

    private static MenuItem Check(string header, string tooltip, bool value, Action<bool> set)
    {
        var item = new MenuItem { Header = header, ToolTip = tooltip, IsCheckable = true, IsChecked = value, StaysOpenOnClick = true, Tag = InjectedTag };
        item.Click += (_, e) =>
        {
            set(item.IsChecked);
            e.Handled = true;
        };
        return item;
    }

    private static MenuItem Disabled(string header, string reason)
    {
        var item = new MenuItem { Header = header };
        Disable(item, reason);
        return item;
    }

    private static void Disable(MenuItem item, string reason)
    {
        item.IsEnabled = false;
        item.ToolTip = reason;
        ToolTipService.SetShowOnDisabled(item, true);
    }

    private static object Tip(string status, IReadOnlyList<string> losses, string? preview)
    {
        var panel = new StackPanel { MaxWidth = 380 };
        panel.Children.Add(new TextBlock { Text = status, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        foreach (string loss in losses)
        {
            panel.Children.Add(new TextBlock { Text = "• " + loss, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        }

        if (!string.IsNullOrWhiteSpace(preview))
        {
            panel.Children.Add(new TextBlock { Text = "Preview", Opacity = 0.75, Margin = new Thickness(0, 8, 0, 2) });
            panel.Children.Add(new TextBlock
            {
                Text = preview,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            });
        }

        return panel;
    }
}
