using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.WritingHelp;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>Elements with a switch: one element for the user, each mode a stored type of its own, and nothing lost on the way.</summary>
public sealed partial class ElementModesTests : IAsyncLifetime
{
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private BoardViewModel Pad => _h.Board;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: new ScriptedDialogs(accept: true), appServices: h => new DictionaryServiceProvider(h.Services).Add<Maswadda.Application.Ports.IDateTimeProvider>(h.Clock));
        _h.Clock.UtcNow = DateTimeOffset.UtcNow;
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public void AList_KeepsDoneFoldedAndMarkers_ThroughEveryMode_AlsoAfterEdits_AndEachSwitchIsOneUndo() => ElementScreen.OnUi(async () =>
    {
        const string Tasks = "[x] Trip\n  [x] Tickets\n  [ ] Hotel\n[ ] شراء الخبز\n[x] Done twice\n[ ] Done twice";
        CanvasItemViewModel card = await AddAsync(CanvasItemType.TaskList, "Plan", Tasks);
        CanvasItemViewModel other = await AddAsync(CanvasItemType.Text, "Other", "x");
        await _h.Connections.SaveAsync(CanvasConnection.Create(_pad.Id, card.Id, other.Id, _h.Clock.UtcNow));
        await ReloadAsync();

        var tree = (TreeViewElementViewModel)await SwitchAsync(card.Id, CanvasItemType.TreeView);
        Assert.Equal("Trip\n  Tickets\n  Hotel\nشراء الخبز\nDone twice\nDone twice", tree.TextContent);
        Assert.Single(Pad.Connections);
        Assert.True(tree.IsSelected);
        await tree.EditAndSaveAsync(() => tree.ToggleFold(tree.Rows[0]));

        var bullets = (BulletListElementViewModel)await SwitchAsync(card.Id, CanvasItemType.BulletList);
        Assert.Equal("Trip\n  Tickets\n  Hotel\nشراء الخبز\nDone twice\nDone twice", bullets.TextContent);
        await bullets.SetMarkerAsync("Arrow");

        // A renamed, a moved, a new and a removed row.
        bullets.Rows[1].Text = "Tickets, by train";
        bullets.AppendRow("New");
        bullets.MoveRowUp(bullets.Rows[3]);
        bullets.RemoveRowWithChildren(bullets.Rows.Last(r => r.Text == "Done twice"));

        CanvasItemViewModel tasks = await SwitchAsync(card.Id, CanvasItemType.TaskList);
        Assert.Equal("[ ] شراء الخبز\n[x] Trip\n  [x] Tickets, by train\n  [ ] Hotel\n[x] Done twice\n[ ] New", tasks.TextContent);
        tree = (TreeViewElementViewModel)await SwitchAsync(card.Id, CanvasItemType.TreeView);
        Assert.Equal("شراء الخبز\n▸ Trip\n  Tickets, by train\n  Hotel\nDone twice\nNew", tree.TextContent);
        Assert.Equal("Arrow", ((BulletListElementViewModel)await SwitchAsync(card.Id, CanvasItemType.BulletList)).BulletMarkerStyle);

        // One undo per switch, back to what was there before.
        await Pad.UndoAsync();
        Assert.Equal(CanvasItemType.TreeView, Card(card.Id).ItemType);
        await Pad.UndoAsync();
        Assert.Equal(tasks.TextContent, Card(card.Id).TextContent);
        await Pad.RedoAsync();
        Assert.Equal(CanvasItemType.TreeView, (await _h.Items.GetByIdAsync(card.Id))!.ItemType);
    });

    [Fact]
    public void AListWithNothingHidden_KeepsNoCopy_AndAClearedOneForgetsIt() => ElementScreen.OnUi(async () =>
    {
        CanvasItemViewModel card = await AddAsync(CanvasItemType.TaskList, "Plan", "[ ] a\n[ ] b");
        Assert.Null((await SwitchAsync(card.Id, CanvasItemType.BulletList)).Model.Metadata);
        CanvasItemViewModel tasks = await SwitchAsync(card.Id, CanvasItemType.TaskList);
        tasks.Model.UpdateText("[x] a", _h.Clock.UtcNow);
        tasks.RefreshFromModel();
        CanvasItemViewModel bullets = await SwitchAsync(card.Id, CanvasItemType.BulletList);
        Assert.NotNull(bullets.Model.Metadata);
        await ((AsyncRelayCommand)bullets.ClearContentCommand).ExecuteAsync(null);
        Assert.Null(Card(card.Id).Model.Metadata);
        CanvasItemViewModel empty = await SwitchAsync(card.Id, CanvasItemType.TaskList);
        Assert.True(string.IsNullOrEmpty(empty.TextContent));
        Assert.Single(((StructuredListElementViewModel)empty).Rows);
    });

    [Fact]
    public async Task ANewOne_StartsEmptyInItsFirstMode_WhateverWasAddedLast()
    {
        foreach (ElementDefinition element in ElementRegistry.Default.SliderEntries.Where(d => d.Modes.Count > 0))
        {
            Assert.Equal(element.Type, element.Modes[0]);
            foreach (CanvasItemType mode in element.Modes)
            {
                CanvasItemViewModel? made = await ElementRegistry.Default.Get(mode).CreateNewAsync(new ElementCreationContext(Pad, new Point(0, 0), _h.Main));
                Assert.False(made!.HasContent);
                Assert.Equal((mode, element.Modes), (made.ItemType, ElementRegistry.Default.Get(mode).Modes));
                Assert.Equal(element.Modes.Select(m => m == mode), made.ModeActions.Select(a => a.IsChecked == true));
                ActionDescriptor menu = made.GetActions(Pad.CreateActionContext(), ActionPlacement.ContextMenu).Single(a => a.Id == "card.mode");
                Assert.Equal(made.ModeActions.Select(a => a.Label), menu.ResolveChildren().Select(a => a.Label));
            }
        }
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheSwitch_StandsOnTheCard_InEveryMode(string theme) => ElementScreen.OnUi(async () =>
    {
        List<CanvasItemViewModel> cards = [];
        foreach (CanvasItemType mode in StructuredListElementViewModel.Modes)
        {
            cards.Add(await AddAsync(mode, "Trip", ElementSamples.TextFor(mode)));
        }

        cards.Add(await AddAsync(CanvasItemType.TaskList, "السفر", "[x] حجز الفندق\n  [ ] تأكيد الموعد\n[ ] شراء التذاكر"));
        cards.Add(await AddAsync(CanvasItemType.TreeView, "المشروع", "▸ الواجهة\n  الأزرار\nالخادم\n  قاعدة البيانات"));
        cards.Add(await AddAsync(CanvasItemType.BulletList, "List", null));
        FrameworkElement drawn = await DrawAsync(cards, theme, $"list-{theme}");
        Assert.Equal(cards.Count, CodeLanguageCardTests.In<Button>(drawn).Count(b => Equals(b.Content, "Tasks")));
    });

    /// <summary>The cards side by side, as they are on the pad.</summary>
    private static async Task<FrameworkElement> DrawAsync(IEnumerable<CanvasItemViewModel> cards, string theme, string picture, double width = 1080, double height = 900)
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var stage = new WrapPanel();
        var host = new Border { Child = stage, Resources = resources, Background = (Brush)resources["WindowBackgroundBrush"] };
        System.Windows.Documents.TextElement.SetForeground(host, (Brush)resources["TextPrimaryBrush"]);
        foreach (CanvasItemViewModel card in cards)
        {
            stage.Children.Add(new Border { Child = ElementScreen.Host(new ElementChrome { DataContext = card }), Margin = new Thickness(12) });
        }

        await ElementScreen.ShowAsync(host, new Size(width, height));
        CardPictures.Save(host, picture, 1.5);
        return host;
    }

    private CanvasItemViewModel Card(Guid id) => Pad.Items.Single(i => i.Id == id);

    private async Task<CanvasItemViewModel> AddAsync(CanvasItemType type, string title, string? text)
    {
        Size size = ElementRegistry.Default.Get(type).DefaultSize;
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, size.Width, size.Height), StorageMode.Inline, _h.Clock.UtcNow, textContent: text);
        await _h.Items.SaveAsync(item);
        await ReloadAsync();
        return Card(item.Id);
    }

    private async Task ReloadAsync() => Pad.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);

    private async Task<CanvasItemViewModel> SwitchAsync(Guid id, CanvasItemType mode)
    {
        await ((AsyncRelayCommand<object>)Card(id).SwitchModeCommand).ExecuteAsync(mode);
        Assert.Equal(mode, (await _h.Items.GetByIdAsync(id))!.ItemType);
        return Card(id);
    }
}
