using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Launcher;

/// <summary>Real clicks and keys that take a service off an Environment card.</summary>
[Collection(PauseTests.Name)]
public sealed class EnvironmentRemoveTests
{
    private const string RemoveIt = "Remove from this card";
    private Window _window = null!;

    [Fact]
    public void TheButtonAndTheDeleteKey_TakeALineOffTheCard_AndUndoPutsItBack() => HiddenDesktop.Run(async () =>
    {
        await using EnvironmentTestKit kit = await EnvironmentTestKit.CreateAsync(new EnvironmentElementCore(new EnvironmentElementData { Own = true }));
        EnvironmentElementViewModel card = kit.Card;
        await card.AddAsync([kit.AddFolder("A"), kit.AddFolder("B"), kit.AddFolder("C"), kit.AddFolder("D")]);
        await ShowAsync(kit);

        await HiddenDesktop.HoverAsync(Lines()[1]);
        Button remove = InLine(1, RemoveIt);
        Assert.Equal((1.0, RemoveIt), (remove.Opacity, remove.ToolTip));
        Picture("environment-remove");
        await HiddenDesktop.ClickAsync(remove);
        await NamesAsync("A", "C", "D");
        Assert.Equal("Removed “B”. It stays in your services.", card.RemovedText);
        Assert.Equal("C", ((Keyboard.FocusedElement as FrameworkElement)?.DataContext as EnvironmentServiceRow)?.Name);
        await HiddenDesktop.PressAsync(_window, Key.Delete); // the next line has the keyboard
        await NamesAsync("A", "D");
        await HiddenDesktop.PressAsync(_window, Key.Delete);
        await NamesAsync("A");
        Picture("environment-undo");
        Assert.Equal((4, 0), (kit.Catalog.Data.Apps.Count, kit.Dialogs.Asked.Count));

        // One step after the other, each to its old place.
        await ClickUndoAsync();
        await NamesAsync("A", "D");
        await ClickUndoAsync();
        await ClickUndoAsync();
        await NamesAsync("A", "B", "C", "D");
        Assert.Null(card.RemovedText);

        // A narrow card has it in the setup.
        await HiddenDesktop.ClickAsync(Buttons(Lines()[0]).Single(b => AutomationProperties.GetHelpText(b) == "Opens the setup"));
        card.UpdateSizeFromResize(320, 420, kit.Clock.UtcNow);
        await HiddenDesktop.SettleAsync();
        Assert.DoesNotContain(Buttons(Lines()[0]), b => b.IsVisible && AutomationProperties.GetName(b) == RemoveIt);
        await HiddenDesktop.ClickAsync(Buttons(_window).Single(b => b.IsVisible && b.Content as string == "Remove"));
        await NamesAsync("B", "C", "D");

        // Held, it can't be removed, and the line says why.
        card.HeldBy = "Sam";
        await Eventually.TrueAsync(() => card.IsHeld);
        Buttons(Lines()[0]).Single(b => AutomationProperties.GetHelpText(b) == "Opens the setup").Focus();
        await HiddenDesktop.PressAsync(_window, Key.Delete);
        Assert.Equal((3, "The card can't be changed now", false), (card.Rows.Count, card.Rows[0].Notice, card.Rows[0].CanRemove));
        _window.Close();

        async Task ClickUndoAsync()
        {
            int before = card.Rows.Count;
            await HiddenDesktop.ClickAsync(Buttons(_window).Single(b => b.IsVisible && AutomationProperties.GetName(b) == "Undo the removal"));
            await Eventually.TrueAsync(() => card.Rows.Count == before + 1);
            await HiddenDesktop.SettleAsync();
        }

        async Task NamesAsync(params string[] names)
        {
            for (int i = 0; i < 100 && !(card.Rows.Select(r => r.Name).SequenceEqual(names) && Keyboard.FocusedElement is Button { IsVisible: true }); i++)
            {
                await Task.Delay(50);
            }

            Assert.Equal((string.Join(' ', names), true), (string.Join(' ', card.Rows.Select(r => r.Name)), Keyboard.FocusedElement is Button { IsVisible: true }));
            await HiddenDesktop.SettleAsync();
            Assert.Contains(card, kit.Harness.Board.Items);
        }
    });

    [Fact]
    public void OnACardWithAllServices_ItAsksAndDeletes_AndARunningOneIsSaidToGoOn() => HiddenDesktop.Run(async () =>
    {
        await using EnvironmentTestKit kit = await EnvironmentTestKit.CreateAsync();
        await kit.Card.AddAsync([kit.AddFolder("A"), kit.AddFolder("B")]);
        await ShowAsync(kit);
        Assert.Equal("Delete this service from every card…", InLine(0, RemoveIt).ToolTip);
        kit.Dialogs.Accept = false;
        await HiddenDesktop.ClickAsync(InLine(0, RemoveIt));
        Assert.Equal(("Delete A?", 2), (Assert.Single(kit.Dialogs.Asked).Title, kit.Card.Rows.Count));
        kit.Dialogs.Accept = true;
        await HiddenDesktop.ClickAsync(InLine(0, RemoveIt));
        await Eventually.TrueAsync(() => kit.Card.Rows.Count == 1);
        _window.Close();
    });

    private async Task ShowAsync(EnvironmentTestKit kit)
    {
        kit.Card.UpdateSizeFromResize(480, 420, kit.Clock.UtcNow);
        (_window, _) = await SmallCard.ShowAsync(kit.Card);
        await Eventually.TrueAsync(() => Lines().Length == kit.Card.Rows.Count);
        await HiddenDesktop.SettleAsync();
    }

    private void Picture(string name) => CardPictures.Save((FrameworkElement)System.Windows.Media.VisualTreeHelper.GetChild(_window, 0), name, 1.5);

    private EnvironmentRowPanel[] Lines() => [.. SmallCard.In<EnvironmentRowPanel>(_window).Where(l => l.IsVisible)];

    private static IEnumerable<Button> Buttons(DependencyObject parent) => SmallCard.In<Button>(parent);

    private Button InLine(int line, string name) => Buttons(Lines()[line]).Single(b => AutomationProperties.GetName(b) == name);
}
