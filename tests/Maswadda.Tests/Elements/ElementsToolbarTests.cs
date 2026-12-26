using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>The Free and Grouped layouts of the elements toolbar.</summary>
public sealed class ElementsToolbarTests
{
    [Fact]
    public void Groups_HoldEverySliderElementOnce_InRegistryOrder_AndAGroupOfOneIsTheElementItself()
    {
        ElementRegistry registry = ElementRegistry.Default;
        IReadOnlyList<object> grouped = registry.GroupedSliderEntries;

        Assert.True(Assert.IsAssignableFrom<ElementDefinition>(grouped[0]).IsPrimaryInSlider);
        Assert.Equal(registry.SliderEntries, grouped.SelectMany(e => e is ElementGroup g ? g.Elements : [(ElementDefinition)e]));

        // After the primary element, each category has exactly one button.
        Assert.Equal(
            registry.SliderEntries.Skip(1).Select(d => d.Category).Distinct(),
            grouped.Skip(1).Select(e => e is ElementGroup g ? g.Category : ((ElementDefinition)e).Category));
        Assert.All(grouped.OfType<ElementGroup>(), g =>
        {
            Assert.True(g.Elements.Count > 1);
            Assert.All(g.Elements, d => Assert.Equal(g.Category, d.Category));
        });
        Assert.Contains(grouped.Skip(1), e => e is ElementDefinition);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void BothLayouts_ShowEachElementOnce(string theme) => HiddenDesktop.Run(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        await h.Main.InitializeAsync();
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        foreach (string layout in new[] { "free", "grouped" })
        {
            // Its XAML asks the app for the styles while it loads. There is no app here, so they are given before that.
            var bar = (ElementsBar)RuntimeHelpers.GetUninitializedObject(typeof(ElementsBar));
            typeof(UserControl).GetConstructor([])!.Invoke(bar, null);
            bar.Resources = new ResourceDictionary { MergedDictionaries = { resources } };
            bar.InitializeComponent();
            bar.DataContext = h.Main;
            var host = new Border { Child = bar, Resources = resources, Background = (Brush)resources["WindowBackgroundBrush"], Padding = new Thickness(8) };
            await ElementScreen.ShowAsync(host, new Size(2600, 60));
            CardPictures.Save(host, $"toolbar-{layout}-{theme}", 1);
            List<string> names = [.. CodeLanguageCardTests.In<ButtonBase>(host).Where(b => b.DataContext is ElementDefinition or ElementGroup && b.ActualWidth > 0).Select(b => System.Windows.Automation.AutomationProperties.GetName(b))];
            Assert.Equal(h.Main.ElementsToolbarEntries.Select(e => e is ElementGroup g ? g.DisplayName : ((ElementDefinition)e).DisplayName), names);
            Assert.Equal(names.Distinct(), names);
            await ((AsyncRelayCommand)h.Main.ToggleElementsToolbarLayoutCommand).ExecuteAsync(null);
        }

        string[] gone = ["Frame", "Flow Shape", "Decision Matrix", "Task List", "Tree View", "Reminder", "Calendar", "Agenda", "App", "Folder", "Pad Portal"];
        Assert.DoesNotContain(ElementRegistry.Default.SliderEntries, e => gone.Contains(e.DisplayName));
    });

    [Fact]
    public async Task Layout_SwitchesFromThePalette_AndSurvivesARestart()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        await h.Main.InitializeAsync();
        Assert.Same(ElementRegistry.Default.SliderEntries, h.Main.ElementsToolbarEntries);

        var changed = new List<string?>();
        h.Main.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        ActionDescriptor action = h.Main.BuildCommandActions().Single(a => a.Id == "app.elementsToolbar");
        Assert.Equal("Elements toolbar: Grouped", action.Label);
        await ((AsyncRelayCommand)action.Command!).ExecuteAsync(null);

        Assert.Same(ElementRegistry.Default.GroupedSliderEntries, h.Main.ElementsToolbarEntries);
        Assert.Contains(nameof(MainViewModel.ElementsToolbarEntries), changed);
        Assert.Equal("Elements toolbar: Free", h.Main.BuildCommandActions().Single(a => a.Id == "app.elementsToolbar").Label);

        // A new process reads the same database.
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(h.Services.GetRequiredService<MaswaddaStorageOptions>());
        await using ServiceProvider restarted = services.BuildServiceProvider();
        await restarted.InitializeMaswaddaStorageAsync();
        Assert.Equal(ElementsToolbarLayout.Grouped, restarted.GetRequiredService<ISettingsService>().Current.ElementsToolbarLayout);
    }

    [Fact]
    public async Task ChoosingAnElementOfAGroup_CreatesItsCard()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        await ((AsyncRelayCommand)h.Main.ToggleElementsToolbarLayoutCommand).ExecuteAsync(null);
        ElementDefinition chosen = h.Main.ElementsToolbarEntries.OfType<ElementGroup>().First().Elements[^1];

        await ((AsyncRelayCommand)h.Main.CreateElementCommand).ExecuteAsync(chosen);

        Assert.Equal(chosen.Type, h.Board.Items.Single().Model.ItemType);
    }
}
