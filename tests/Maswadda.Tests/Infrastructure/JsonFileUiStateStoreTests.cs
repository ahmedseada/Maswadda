using Maswadda.Application.Models;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Infrastructure;

[Trait("Category", "Infrastructure")]
public sealed class JsonFileUiStateStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaUiState_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task SavesAndLoadsByKey_AndSurvivesACorruptFile()
    {
        var options = new MaswaddaStorageOptions { DataDirectory = _root };
        var store = new JsonFileUiStateStore(options, NullLogger<JsonFileUiStateStore>.Instance);

        Assert.Null(await store.LoadAsync<SidebarPreferences>(SidebarPreferences.StorageKey));
        await store.SaveAsync(SidebarPreferences.StorageKey, new SidebarPreferences { PadsSort = PadSortMode.RecentlyEdited, PinnedCollapsed = true });
        await store.SaveAsync("other", new SidebarPreferences { FoldersSort = PadSortMode.Name });

        var reopened = new JsonFileUiStateStore(options, NullLogger<JsonFileUiStateStore>.Instance);
        SidebarPreferences? loaded = await reopened.LoadAsync<SidebarPreferences>(SidebarPreferences.StorageKey);
        Assert.Equal(PadSortMode.RecentlyEdited, loaded!.PadsSort);
        Assert.True(loaded.PinnedCollapsed);
        Assert.Equal(PadSortMode.Name, (await reopened.LoadAsync<SidebarPreferences>("other"))!.FoldersSort);

        await File.WriteAllTextAsync(Path.Combine(_root, "ui-state.json"), "{ not json");
        Assert.Null(await reopened.LoadAsync<SidebarPreferences>(SidebarPreferences.StorageKey));
        await reopened.SaveAsync(SidebarPreferences.StorageKey, new SidebarPreferences());
        Assert.NotNull(await reopened.LoadAsync<SidebarPreferences>(SidebarPreferences.StorageKey));
    }
}
