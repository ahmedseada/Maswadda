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
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Frameless on every registered element type: offered, toggled, saved, and drawn without a box. The types come from the
/// registry, so a new element whose body draws a box of its own fails here until it uses the shared panel style.
/// </summary>
public sealed class FramelessDrawnCardTests : IDisposable
{
    private const string Frameless = "{\"frame\":\"frameless\"}";
    private const string Standard = "{\"frame\":\"standard\"}";

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaFramelessDrawn_").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void EveryType_DrawnFrameless_HasNoBoxAroundIt(string theme) => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var problems = new List<string>();
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            using CanvasItemViewModel card = await ElementSamples.CreateAsync(definition, _folder, Frameless);
            ElementChrome chrome = await DrawAsync(card, resources);
            FrameworkElement body = Part(chrome, "PART_BodyHost");
            if (body.ActualWidth < 1 || VisualTreeHelper.GetChildrenCount(body) == 0)
            {
                problems.Add($"{definition.Type}: its body was not drawn");
            }

            var frame = (Border)Part(chrome, "PART_Card");
            if (IsPainted(frame.Background) || frame.BorderThickness != default || Part(chrome, "PART_HeaderHost").IsVisibleToUser())
            {
                problems.Add($"{definition.Type}: the shared frame shows");
            }

            problems.AddRange(BoxesAcross(body, resources).Select(box =>
                $"{definition.Type}: a {box.ActualWidth:0} x {box.ActualHeight:0} box in its body; use ElementInsetPanelStyle for it"));
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    });

    [Fact]
    public void OnlyTheOutermostPanelGoes_AndOnlyWhileTheCardIsFrameless() => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources("Dark");
        ElementDefinition code = ElementRegistry.Default.Get(CanvasItemType.Code);
        using CanvasItemViewModel card = await ElementSamples.CreateAsync(code, _folder, Standard, backgroundColor: "#FEF3C7");
        ElementChrome chrome = await DrawAsync(card, resources);
        FrameworkElement body = Part(chrome, "PART_BodyHost");
        Assert.NotEmpty(BoxesAcross(body, resources));

        card.ApplyFrame(CardFrame.Frameless, DateTimeOffset.UtcNow);
        await ElementScreen.ShowAsync((FrameworkElement)chrome.Parent, new Size(600, 400));
        Assert.Empty(BoxesAcross(body, resources));
        Assert.Equal(Color.FromRgb(0xFE, 0xF3, 0xC7), ((SolidColorBrush)((Border)Part(chrome, "PART_Card")).Background).Color);
        Assert.False(Part(chrome, "PART_HeaderHost").IsVisibleToUser());

        card.IsSelected = true;
        Assert.True(Part(chrome, "PART_HeaderHost").IsVisibleToUser());
        Assert.True(Part(chrome, "PART_ResizeHandles").IsVisibleToUser());

        // Folded, a card is only its header.
        card.IsSelected = false;
        Assert.False(Part(chrome, "PART_HeaderHost").IsVisibleToUser());
        card.IsCollapsed = true;
        Assert.True(Part(chrome, "PART_HeaderHost").IsVisibleToUser());
        card.IsCollapsed = false;

        card.ApplyFrame(CardFrame.Standard, DateTimeOffset.UtcNow);
        await ElementScreen.ShowAsync((FrameworkElement)chrome.Parent, new Size(600, 400));
        Assert.NotEmpty(BoxesAcross(body, resources));

        // The popup shows the panel of a frameless card.
        card.ApplyFrame(CardFrame.Frameless, DateTimeOffset.UtcNow);
        var popup = new ContentPresenter { Content = card };
        ElementChrome.SetOwner(popup, card);
        ElementChrome.SetIsPreview(popup, true);
        Border host = ElementScreen.Host(popup);
        host.Resources = resources;
        await ElementScreen.ShowAsync(host, new Size(400, 300));
        Assert.NotEmpty(BoxesAcross(popup, resources));

        // A panel inside a panel, and a field, keep their box.
        var inner = new Border { Style = (Style)resources["ElementInsetPanelStyle"] };
        var outer = new Border { Style = (Style)resources["ElementInsetPanelStyle"], Child = inner };
        var field = new Border { Style = (Style)resources["ElementFieldPanelStyle"] };
        Border frameless = ElementScreen.Host(new StackPanel { Children = { outer, field } });
        ElementChrome.SetIsBodyFrameless(frameless, true);
        await ElementScreen.ShowAsync(frameless, new Size(200, 200));
        Assert.Equal([false, true, true], new[] { outer, inner, field }.Select(IsBox));
    });

    [Fact]
    public async Task EveryType_OffersFrameless_AndKeepsItAcrossAReload()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        Board pad = await harness.OpenPadAsync([.. ElementRegistry.Default.All.Select(d => (Func<Guid, CanvasItem>)(id => CanvasItem.Create(
            id, d.Type, d.DisplayName, CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, harness.Clock.UtcNow, d.LoadCore(null)?.Save())))]);
        BoardViewModel board = harness.Board;
        Assert.Equal(ElementRegistry.Default.All.Count, board.Items.Count);

        foreach (CanvasItemViewModel card in board.Items.ToList())
        {
            ActionDescriptor action = Assert.Single(card.GetActions(((IElementHost)board).CreateActionContext(), ActionPlacement.ContextMenu), a => a.Id == "card.frameless");
            Assert.Equal(card.IsFrameless, action.IsChecked);
            board.SelectItem(card, additive: false);
            await board.ToggleSelectedFramelessAsync();
        }

        Dictionary<Guid, CardFrame> chosen = board.Items.ToDictionary(i => i.Id, i => i.EffectiveFrame);
        Assert.All(board.Items, i => Assert.NotEqual(i.DefaultFrame, i.EffectiveFrame));
        board.LoadSnapshot((await harness.Workspace.LoadBoardAsync(pad.Id))!);
        Assert.Equal(chosen, board.Items.ToDictionary(i => i.Id, i => i.EffectiveFrame));
    }

    private static async Task<ElementChrome> DrawAsync(CanvasItemViewModel card, ResourceDictionary resources)
    {
        var chrome = new ElementChrome { DataContext = card };
        Border pad = ElementScreen.Host(chrome);
        pad.Resources = resources;
        await ElementScreen.ShowAsync(pad, new Size(card.Width + 20, card.Height + 20));
        return chrome;
    }

    private static FrameworkElement Part(ElementChrome chrome, string name) => (FrameworkElement)chrome.Template.FindName(name, chrome);

    /// <summary>
    /// The painted boxes that a body puts around its content: borders and panels of its own template as wide as the body.
    /// Rows of a list, the insides of controls (a grid of data, an input box) and the shared field boxes have a meaning.
    /// </summary>
    private static IEnumerable<FrameworkElement> BoxesAcross(FrameworkElement body, ResourceDictionary resources)
    {
        var found = new List<FrameworkElement>();
        Look(body);
        return found;

        void Look(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                if (VisualTreeHelper.GetChild(parent, i) is not FrameworkElement { Visibility: Visibility.Visible } child ||
                    child is ItemsControl or System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.ButtonBase ||
                    child.Style == resources["ElementFieldPanelStyle"])
                {
                    continue;
                }

                // Lower ones are one-line messages.
                if (child.ActualWidth >= body.ActualWidth * 0.9 && child.ActualHeight >= 24 && IsBox(child))
                {
                    found.Add(child);
                }

                Look(child);
            }
        }
    }

    private static bool IsBox(FrameworkElement element) => element switch
    {
        Border border => IsPainted(border.Background) || (IsPainted(border.BorderBrush) && GoesAround(border.BorderThickness)),
        Panel panel => IsPainted(panel.Background),
        Control control => IsPainted(control.Background) || (IsPainted(control.BorderBrush) && GoesAround(control.BorderThickness)),
        _ => false
    };

    /// <summary>A line on one side only separates.</summary>
    private static bool GoesAround(Thickness line) => line is { Left: > 0, Top: > 0, Right: > 0, Bottom: > 0 };

    private static bool IsPainted(Brush? brush) => brush is not (null or SolidColorBrush { Color.A: 0 });
}

file static class Visuals
{
    /// <summary><c>IsVisible</c> is false off-screen, so the chrome's own setting is read.</summary>
    public static bool IsVisibleToUser(this FrameworkElement element) => element.Visibility == Visibility.Visible;
}
