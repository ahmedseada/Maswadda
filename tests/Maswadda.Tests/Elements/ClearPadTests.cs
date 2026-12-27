using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Elements;

/// <summary>Clear pad: it asks, takes every card and line, and one undo brings all of it back. Its button is beside Undo and Redo.</summary>
[Collection(PauseTests.Name)]
public sealed class ClearPadTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly ScriptedDialogs _dialogs = new(accept: false);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private BoardViewModel Pad => _h.Board;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock));
        _pad = await _h.CreatePadAsync("Trip");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public void ItAsks_TakesEverything_AndOneUndoBringsItBack() => ElementScreen.OnUi(async () =>
    {
        Assert.False(Pad.ClearPadCommand.CanExecute(null)); // an empty pad
        await FillAsync(3);
        Assert.True(Pad.ClearPadCommand.CanExecute(null));

        await ClearAsync();
        Assert.Contains("All 3 cards", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);
        Assert.Equal((3, 2), (Pad.Items.Count, Pad.Connections.Count)); // "Cancel" leaves all of it

        _dialogs.Accept = true;
        await ClearAsync();
        Assert.Empty(Pad.Items);
        Assert.Empty(Pad.Connections);
        Assert.Empty(await _h.Items.GetByBoardIdAsync(_pad.Id));
        Assert.Empty(await _h.Connections.GetByBoardIdAsync(_pad.Id));
        Assert.False(Pad.ClearPadCommand.CanExecute(null));
        Assert.Contains("Clear the pad", Pad.UndoToolTip, StringComparison.Ordinal);

        Assert.True(await Pad.UndoAsync());
        Assert.Equal((3, 2), (Pad.Items.Count, Pad.Connections.Count));
        Assert.Equal((3, 2), ((await _h.Items.GetByBoardIdAsync(_pad.Id)).Count, (await _h.Connections.GetByBoardIdAsync(_pad.Id)).Count));
        Assert.True(Pad.ClearPadCommand.CanExecute(null));
        Assert.True(await Pad.RedoAsync());
        Assert.Empty(Pad.Items);
    });

    [Fact]
    public void AFullPad_IsCleared_WithoutHoldingTheWindow() => ElementScreen.OnUi(async () =>
    {
        await FillAsync(300);
        _dialogs.Accept = true;
        TimeSpan clear = await UiPause.LongestAsync(ClearAsync);
        TimeSpan undo = await UiPause.LongestAsync(() => Pad.UndoAsync());
        output.WriteLine($"300 cards: clear {clear.TotalMilliseconds:0} ms, undo {undo.TotalMilliseconds:0} ms");
        Assert.Equal(300, Pad.Items.Count);
        Assert.True(clear < UiPause.Allowed, $"{clear.TotalMilliseconds:0} ms");
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void TheToolbar_HasTheThreeButtons(string theme) => ElementScreen.OnUi(async () =>
    {
        await FillAsync(1);
        XElement group = XDocument.Load(RepoPaths.File("src/Maswadda.App/MainWindow.xaml")).Descendants()
            .First(e => e.Name.LocalName == "Button" && e.Attribute("Command")?.Value == "{Binding Board.UndoCommand}").Ancestors().First(e => e.Name.LocalName == "Border");
        var frame = (Grid)XamlReader.Parse("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Background=\"{DynamicResource ToolbarBackgroundBrush}\"/>");
        frame.Resources = ElementScreen.LoadResources(theme);
        var root = new ParserContext();
        root.XmlnsDictionary.Add(string.Empty, "http://schemas.microsoft.com/winfx/2006/xaml/presentation");
        string xaml = group.ToString().Replace("StaticResource", "DynamicResource", StringComparison.Ordinal);
        frame.Children.Add((UIElement)XamlReader.Parse(xaml, root));
        frame.DataContext = _h.Main;
        frame.Measure(new Size(700, 60));
        frame.Arrange(new Rect(0, 0, 700, 60));
        frame.UpdateLayout();
        var panel = (StackPanel)((Border)frame.Children[0]).Child;
        Button[] buttons = [.. panel.Children.OfType<Button>().Take(3)];
        Assert.Equal(["Undo", "Redo", "Clear pad"], buttons.Select(System.Windows.Automation.AutomationProperties.GetName));
        Assert.True(buttons[2].IsEnabled);
        Assert.False(buttons[1].IsEnabled); // nothing was undone
        CardPictures.Save(frame, $"clear-pad-{theme}");
    });

    private async Task ClearAsync() => await ((AsyncRelayCommand)Pad.ClearPadCommand).ExecuteAsync(null);

    private async Task FillAsync(int count)
    {
        CanvasItem? last = null;
        for (int i = 0; i < count; i++)
        {
            CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Text, $"Card {i}", CanvasRect.Create(i % 20 * 200, i / 20 * 120, 180, 100), StorageMode.Inline, _h.Clock.UtcNow, "words");
            await _h.Items.SaveAsync(item);
            if (last is not null)
            {
                await _h.Connections.SaveAsync(CanvasConnection.Create(_pad.Id, last.Id, item.Id, _h.Clock.UtcNow));
            }

            last = item;
        }

        Pad.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);
    }
}
