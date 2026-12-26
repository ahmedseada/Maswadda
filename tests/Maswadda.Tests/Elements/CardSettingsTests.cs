using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>"Settings…" at the end of every card's right-click menu.</summary>
public sealed class CardSettingsTests
{
    [Fact]
    public void EveryElement_HasSettingsLastInItsMenu_AndOpensItsOwn() => ElementScreen.OnUi(async () =>
    {
        var services = new Late();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(appServices: _ => services);
        services.Settings = h.Main.Settings;
        Board pad = await h.CreatePadAsync("Pad");
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            await h.Items.SaveAsync(CanvasItem.Create(pad.Id, definition.Type, "Card", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, h.Clock.UtcNow));
        }

        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            CanvasItemViewModel card = h.Board.Items.Single(i => i.ItemType == definition.Type);
            IReadOnlyList<ActionDescriptor> actions = card.GetActions(h.Board.CreateActionContext());
            ActionDescriptor last = CardActionLayout.GroupForContextMenu([.. actions.Where(a => (a.Placement & ActionPlacement.ContextMenu) != 0)])[^1];
            Assert.Equal(("card.settings", "Settings…"), (last.Id, last.Label));
            last.Command!.Execute(null);

            SettingDescriptor? own = definition.SettingsKey is { } key ? SettingsCatalog.Find(key) ?? throw new InvalidOperationException($"{definition.Type}: no setting {key}") : null;
            Assert.True(h.Main.Settings.IsOpen);
            Assert.Equal((own?.Category ?? SettingCategory.Elements, own?.Label ?? string.Empty), (h.Main.Settings.SelectedCategory!.Id, h.Main.Settings.SearchText));
            h.Main.Settings.IsOpen = false;
        }
    });

    private sealed class Late : IServiceProvider
    {
        public SettingsViewModel? Settings { get; set; }

        public object? GetService(Type serviceType) => serviceType == typeof(SettingsViewModel) ? Settings : null;
    }
}
