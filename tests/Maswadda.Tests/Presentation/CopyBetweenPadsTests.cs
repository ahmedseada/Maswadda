using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>Copy to Pad, and Ctrl+C / Ctrl+V of cards on the same pad, another pad and in another tab.</summary>
[Trait("Category", "Presentation")]
public sealed class CopyBetweenPadsTests
{
    [Fact]
    public async Task CopyToPad_KeepsEveryTypesData_TheArrangementAndTheLines_AndUndoBelongsToThisPad()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        (Board from, Board to) = await TwoPadsAsync(h);
        CanvasItem resident = await SaveAsync(h, to.Id, CanvasItemType.Text, "Resident", 100, 50);
        var saved = new List<CanvasItem>();
        foreach (CanvasItemType type in Enum.GetValues<CanvasItemType>().Where(t => t != CanvasItemType.Secret))
        {
            saved.Add(await SaveAsync(h, from.Id, type, $"{type} card", saved.Count * 300, saved.Count % 3 * 200));
        }

        string file = await h.Vault.SaveBytesAsync(from.Id, ".png", [1, 2, 3]);
        CanvasItem picture = CanvasItem.Create(from.Id, CanvasItemType.Image, "Picture", CanvasRect.Create(0, 900, 200, 200), StorageMode.VaultManaged,
            h.Clock.UtcNow, filePath: file, originalFileName: "pic.png", mimeType: "image/png", fileSizeBytes: 3);
        await h.Items.SaveAsync(picture);
        await h.Main.OpenPadAsync(from.Id);
        BoardViewModel board = h.Board;
        await board.ConnectCardsAsync(Card(board, saved[0].Id), Card(board, saved[1].Id));
        Dictionary<string, CanvasItem> sources = (await h.Items.GetByBoardIdAsync(from.Id)).ToDictionary(i => i.Title);

        board.SelectByIds(sources.Values.Select(i => i.Id));
        await RunAsync(board.CopySelectedToPadCommand, to.Id);

        Assert.Equal(sources.Count, board.Items.Count);
        Assert.Equal(sources.Count, board.GetSelectedItems().Count); // the originals stay, still selected
        List<CanvasItem> copies = (await h.Items.GetByBoardIdAsync(to.Id)).Where(i => i.Id != resident.Id).ToList();
        Assert.Equal(sources.Count, copies.Count);
        double dx = copies.Min(c => c.Bounds.X) - sources.Values.Min(c => c.Bounds.X);
        double dy = copies.Min(c => c.Bounds.Y) - sources.Values.Min(c => c.Bounds.Y);
        Assert.True(copies.Min(c => c.Bounds.X) >= resident.Bounds.Right);
        foreach (CanvasItem copy in copies)
        {
            CanvasItem source = sources[copy.Title];
            CanvasItem expected = CanvasItemCopy.With(source, id: copy.Id, boardId: to.Id, filePath: copy.FilePath,
                bounds: CanvasRect.Create(source.Bounds.X + dx, source.Bounds.Y + dy, source.Bounds.Width, source.Bounds.Height));
            expected.SetZIndex(copy.ZIndex, copy.UpdatedAt);
            Assert.True(CanvasItemCopy.SameState(expected, copy), $"{copy.ItemType} lost something");
        }

        CanvasItem pictureCopy = copies.Single(c => c.Title == "Picture");
        Assert.NotEqual(file, pictureCopy.FilePath);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(h.Vault.ResolveAbsolutePath(pictureCopy.FilePath!)));
        Assert.Equal(("pic.png", "image/png", 3L), (pictureCopy.OriginalFileName, pictureCopy.MimeType, pictureCopy.FileSizeBytes));
        CanvasConnection line = Assert.Single(await h.ReloadConnectionsAsync(to.Id));
        Assert.Equal((copies.Single(c => c.Title == saved[0].Title).Id, copies.Single(c => c.Title == saved[1].Title).Id), (line.SourceItemId, line.TargetItemId));

        // As with Move to Pad, the step is on the pad where it was done, and only there.
        await h.Main.OpenPadAsync(to.Id);
        Assert.False(board.CanUndo);
        await h.Main.OpenPadAsync(from.Id);
        Assert.Contains("to Target", board.UndoToolTip, StringComparison.Ordinal);
        Assert.True(await board.UndoAsync());
        Assert.Equal(resident.Id, Assert.Single(await h.Items.GetByBoardIdAsync(to.Id)).Id);
        Assert.Equal(sources.Count, board.Items.Count);
        Assert.True(await board.RedoAsync());
        Assert.Equal(sources.Count + 1, (await h.Items.GetByBoardIdAsync(to.Id)).Count);
        Assert.Single(await h.ReloadConnectionsAsync(to.Id));
    }

    [Fact]
    public async Task CtrlC_CtrlV_PastesRealCards_InAnotherTabAndOnTheSamePad_EachPasteOffset()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        (Board from, Board to) = await TwoPadsAsync(h);
        CanvasItem list = await SaveAsync(h, from.Id, CanvasItemType.TaskList, "Todo", 10, 10, "[ ] buy\n[x] call");
        CanvasItem code = await SaveAsync(h, from.Id, CanvasItemType.Code, "Code", 400, 90, "int x;");
        await h.Main.OpenPadAsync(from.Id);
        BoardViewModel board = h.Board;
        await board.ConnectCardsAsync(Card(board, list.Id), Card(board, code.Id));
        board.SelectByIds([list.Id, code.Id]);
        Assert.True(h.Main.TryRunShortcut(Key.C, ModifierKeys.Control, isTyping: false, inCardEditor: false));
        Assert.Contains("int x;", h.Clipboard.LastSetText, StringComparison.Ordinal); // other programs still get the text

        // The card changes after the copy: the paste takes it as it is now.
        CanvasItem changed = (await h.Items.GetByIdAsync(code.Id))!;
        changed.UpdateText("int y;", h.Clock.UtcNow);
        await h.Items.SaveAsync(changed);

        await h.Main.OpenPadAsync(to.Id, inNewTab: true);
        await RunAsync(h.Main.PasteCommand);
        Assert.Equal(2, board.Items.Count);
        Assert.Equal(2, board.GetSelectedItems().Count);
        Assert.Single(board.Connections);
        CanvasItemViewModel pastedList = board.Items.Single(i => i.ItemType == CanvasItemType.TaskList);
        CanvasItemViewModel pastedCode = board.Items.Single(i => i.ItemType == CanvasItemType.Code);
        Assert.Equal("int y;", pastedCode.TextContent);
        Assert.Equal((390.0, 80.0), (pastedCode.X - pastedList.X, pastedCode.Y - pastedList.Y));

        await RunAsync(h.Main.PasteCommand);
        Assert.Equal(4, board.Items.Count);
        Assert.Equal(4, board.Items.Select(i => (i.X, i.Y)).Distinct().Count());
        Assert.True(await board.UndoAsync());
        Assert.True(await board.UndoAsync());
        Assert.Empty(board.Items);
        Assert.Empty(await h.Items.GetByBoardIdAsync(to.Id));

        await h.Main.OpenPadAsync(from.Id, inNewTab: true);
        await RunAsync(h.Main.PasteCommand);
        Assert.Equal(4, board.Items.Count);
        Assert.Equal(2, board.Connections.Count);
    }

    [Fact]
    public async Task Paste_FallsBackToTheText_WhenTheCardsAreGone_OrTextWasAskedFor()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        (Board from, Board to) = await TwoPadsAsync(h);
        CanvasItem code = await SaveAsync(h, from.Id, CanvasItemType.Code, "Code", 0, 0, "int x;");
        await h.Main.OpenPadAsync(from.Id);
        BoardViewModel board = h.Board;

        board.SelectByIds([code.Id]);
        board.CopyPlainCommand.Execute(null);
        await RunAsync(h.Main.PasteCleanCommand); // Ctrl+Shift+V
        Assert.Equal(CanvasItemType.Text, Assert.Single(board.GetSelectedItems()).ItemType);

        board.SelectByIds([code.Id]);
        board.CopyFormattedCommand.Execute(null); // Ctrl+Shift+C is text for elsewhere, so it pastes as text
        await RunAsync(h.Main.PasteCommand);
        Assert.Contains("```", Assert.Single(board.GetSelectedItems()).TextContent, StringComparison.Ordinal);

        board.SelectByIds([code.Id]);
        board.CopyPlainCommand.Execute(null);
        await RunAsync(board.DeleteSelectedCommand);
        Assert.Null(await h.Items.GetByIdAsync(code.Id));
        await h.Main.OpenPadAsync(to.Id);
        await RunAsync(h.Main.PasteCommand);
        CanvasItemViewModel pasted = Assert.Single(board.Items);
        Assert.Equal((CanvasItemType.Text, "int x;"), (pasted.ItemType, pasted.TextContent));
    }

    [Fact]
    public async Task Secrets_StayOutOfTheClipboardAndOutOfEveryCopy()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        (Board from, Board to) = await TwoPadsAsync(h);
        CanvasItem secret = await SaveAsync(h, from.Id, CanvasItemType.Secret, "Key", 0, 0, """{"label":"Key","protectedValue":"c2VjcmV0","scheme":"test"}""");
        CanvasItem note = await SaveAsync(h, from.Id, CanvasItemType.Text, "Note", 300, 0, "hello");
        await h.Main.OpenPadAsync(from.Id);
        BoardViewModel board = h.Board;

        board.SelectByIds([secret.Id, note.Id]);
        board.CopyPlainCommand.Execute(null);
        Assert.DoesNotContain("c2VjcmV0", h.Clipboard.LastSetText, StringComparison.Ordinal);
        Assert.Equal($"{from.Id:D}\n{note.Id:D}", h.Clipboard.LastSetCards); // ids only, and not the secret card's

        await RunAsync(board.CopySelectedToPadCommand, to.Id);
        Assert.Equal("Note", Assert.Single(await h.Items.GetByBoardIdAsync(to.Id)).Title);
        Assert.Contains(h.Main.Notifications.Notifications, n => n.Title == "Copied" && n.Message.Contains("never copied", StringComparison.Ordinal));

        // Ids put there by hand do not get round it either.
        h.Clipboard.SetCards(new ClipboardCards(from.Id, [secret.Id]), "text");
        await h.Main.OpenPadAsync(to.Id);
        await RunAsync(h.Main.PasteCommand);
        Assert.Single(board.Items);
        Assert.Null(ClipboardCards.Read("something else"));
    }

    [Fact]
    public async Task AFoldedFrame_BringsItsCards_AndTheCopyFoldsItsOwn()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        (Board from, Board to) = await TwoPadsAsync(h);
        CanvasItem inside = await SaveAsync(h, from.Id, CanvasItemType.Text, "Inside", 50, 80, "inside");
        CanvasItem frame = CanvasItem.Create(from.Id, CanvasItemType.Frame, "Frame", CanvasRect.Create(0, 0, 640, 420), StorageMode.Inline, h.Clock.UtcNow,
            textContent: new FrameElementCore(new FrameElementData { CollapsedChildIds = [inside.Id] }).Save());
        frame.SetCollapsed(true, h.Clock.UtcNow);
        await h.Items.SaveAsync(frame);
        inside.SetMetadata($$"""{"templateOutput":"{{frame.Id:D}}"}""", h.Clock.UtcNow); // a card that names another one
        await h.Items.SaveAsync(inside);
        await h.Main.OpenPadAsync(from.Id);
        BoardViewModel board = h.Board;

        board.SelectByIds([frame.Id]);
        board.CopyPlainCommand.Execute(null);
        await h.Main.OpenPadAsync(to.Id);
        await RunAsync(h.Main.PasteCommand);

        CanvasItemViewModel insideCopy = board.Items.Single(i => i.Title == "Inside");
        var frameCopy = (FrameElementViewModel)board.Items.Single(i => i.Title == "Frame");
        Assert.True(frameCopy.IsCollapsed);
        Assert.Equal([insideCopy.Id], frameCopy.GetMembers().Select(m => m.Id));
        Assert.True(FrameMembership.IsHidden(insideCopy.Id));
        Assert.Contains(frameCopy.Id.ToString("D"), insideCopy.Model.Metadata, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyToPad_IsInTheMenuAndThePalette_WithTheOtherPads()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        (Board from, Board to) = await TwoPadsAsync(h);
        CanvasItem note = await SaveAsync(h, from.Id, CanvasItemType.Text, "Note", 0, 0);
        await h.Main.OpenPadAsync(from.Id);
        h.Board.SelectByIds([note.Id]);

        foreach (ActionPlacement place in new[] { ActionPlacement.ContextMenu, ActionPlacement.CommandPalette })
        {
            IReadOnlyList<ActionDescriptor> actions = Card(h.Board, note.Id).GetActions(h.Board.CreateActionContext(), place);
            Assert.Equal("Target", Assert.Single(actions.Single(a => a.Id == "edit.copyToPad").Children).Label);
        }
    }

    private static async Task<(Board From, Board To)> TwoPadsAsync(PadWorkspaceHarness h)
    {
        Board from = await h.CreatePadAsync("Source");
        Board to = await h.CreatePadAsync("Target");
        await h.Main.InitializeAsync();
        return (from, to);
    }

    private static async Task<CanvasItem> SaveAsync(PadWorkspaceHarness h, Guid pad, CanvasItemType type, string title, double x, double y, string? text = "some text")
    {
        CanvasItem item = CanvasItem.Create(pad, type, title, CanvasRect.Create(x, y, 260, 140), StorageMode.Inline, h.Clock.UtcNow,
            textContent: text, fontSize: 17, isBold: true, textColor: "#112233", backgroundColor: "#FEF3C7", borderColor: "#3B82F6");
        item.SetMetadata("""{"frameless":true}""", h.Clock.UtcNow);
        await h.Items.SaveAsync(item);
        return item;
    }

    private static CanvasItemViewModel Card(BoardViewModel board, Guid id) => board.Items.Single(i => i.Id == id);

    private static Task RunAsync(ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter));
        return ((AsyncRelayCommand)command).ExecuteAsync(parameter);
    }
}
