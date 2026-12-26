using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Presentation;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>The header-less text a double click on the pad makes: it stays, also with nothing in it.</summary>
public sealed class QuickTextTests
{
    [Fact]
    public async Task AnEmptyQuickText_StaysOnThePad_UntilItIsUndone()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);

        CanvasItemViewModel text = (await h.Board.CreateTextNoteAtAsync(10, 10, enterEditMode: true, isMinimal: true))!;
        await text.CommitEditsAsync(); // a click beside it
        text.IsEditing = true;
        await h.Board.CommitAllEditsAsync(); // another action of the board
        Assert.Same(text, Assert.Single(h.Board.Items));
        Assert.False(text.IsEditing);
        Assert.Single(await h.Items.GetByBoardIdAsync(pad.Id));

        text.TextContent = "written";
        await text.CommitEditsAsync();
        text.TextContent = string.Empty;
        await text.CommitEditsAsync();
        Assert.Single(await h.Items.GetByBoardIdAsync(pad.Id));

        await h.Board.UndoAsync();
        Assert.Equal("written", Assert.Single(h.Board.Items).TextContent);
        await h.Board.UndoAsync();
        await h.Board.UndoAsync();
        Assert.Empty(h.Board.Items);
    }

    [Theory]
    [InlineData(true, "", true)]
    [InlineData(true, null, true)]
    [InlineData(true, "words", false)]
    [InlineData(false, "", false)] // a note has a header to see it by
    public void AnEmptyQuickText_CanBeSeen(bool minimal, string? written, bool shown) => ElementScreen.OnUi(async () =>
    {
        CanvasItem item = CanvasItem.Create(Guid.NewGuid(), CanvasItemType.Text, "Quick Text", CanvasRect.Create(0, 0, 220, 88),
            StorageMode.Inline, DateTimeOffset.UnixEpoch, textContent: written, isMinimal: minimal);
        using CanvasItemViewModel text = ElementRegistry.Default.CreateViewModel(item, new ElementServices(
            new FakeVaultStorageService(Path.GetTempPath()), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance));
        var body = new ContentPresenter { Content = text };
        ElementChrome.SetOwner(body, text);
        Border host = ElementScreen.Host(body);
        host.Resources = ElementScreen.LoadResources("Light");
        await ElementScreen.ShowAsync(host, new Size(220, 88));
        Assert.Equal(shown, HintIsShown());
        text.IsEditing = true;
        Assert.False(HintIsShown());

        bool HintIsShown() => Texts(body).Single(t => t.Text == "Empty text").Visibility == Visibility.Visible;
    });

    private static IEnumerable<TextBlock> Texts(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            foreach (TextBlock text in child is TextBlock block ? [block] : Texts(child))
            {
                yield return text;
            }
        }
    }
}
