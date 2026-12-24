using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Infrastructure;

[Trait("Category", "Infrastructure")]
public sealed class SqliteSettingsServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly MaswaddaStorageOptions _options;

    public SqliteSettingsServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaSettingsTests_{Guid.NewGuid():N}");
        _options = new MaswaddaStorageOptions
        {
            DataDirectory = _tempRoot
        };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        if (!Directory.Exists(_tempRoot))
        {
            return;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task LoadAsync_WhenDatabaseIsFresh_ReturnsDefaultSettings()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        ISettingsService settingsService = sp.GetRequiredService<ISettingsService>();
        Assert.IsType<SqliteSettingsService>(settingsService);

        AppSettings loaded = await settingsService.LoadAsync();

        Assert.Equal(AppSettings.Default, loaded);
        Assert.Equal(AppSettings.Default, settingsService.Current);
        Assert.False(loaded.IsDarkTheme);
        Assert.False(loaded.DefaultRtlText);
        Assert.Equal(13.0, loaded.DefaultFontSize);
        Assert.True(loaded.ShowToastNotifications);
        Assert.Equal(5, loaded.ToastDurationSeconds);
        Assert.False(loaded.DefaultGridSnap);
        Assert.Equal(24.0, loaded.GridSize);
        Assert.Equal(0.12, loaded.ZoomStep);
        Assert.False(loaded.ConfirmBeforeDelete);
        Assert.True(loaded.OpenPreviewOnDoubleClick);
        Assert.Equal(StorageMode.ExternalLinked, loaded.DefaultDroppedFileStorage);
        Assert.Equal(256, loaded.MaxInlineTextPreviewKb);
        Assert.False(loaded.VerboseLogging);
        Assert.False(loaded.AutoPlayMediaInPreview);
        Assert.Equal(15, loaded.MaxVoiceNoteMinutes);
        Assert.False(loaded.EnableAiFeatures);
        Assert.True(loaded.EnableVoiceTranscription);
        Assert.True(loaded.EnableImageAndPdfOcr);
        Assert.True(loaded.EnableSmartSummariesAndRewrite);
        Assert.Equal("Doodle", loaded.DefaultCanvasBackground);
        Assert.True(loaded.DefaultShowCodeLineNumbers);
        Assert.False(loaded.WrapCodeLines);
        Assert.Equal("csharp", loaded.DefaultCodeLanguage);
        Assert.True(loaded.EnableLocalRagSearch);
        Assert.Equal(IdrakComputeDevice.Auto, loaded.PreferredIdrakDevice);
        Assert.Null(loaded.IdrakModelsDirectory);
    }

    [Fact]
    public async Task SaveAsync_CustomSettingsPersistAcrossFreshServiceProvider()
    {
        string modelsDir = Path.Combine(_tempRoot, "IdrakModels");
        AppSettings custom = new()
        {
            Theme = AppTheme.Dracula,
            DefaultRtlText = false,
            DefaultFontSize = 16.5,
            ShowToastNotifications = false,
            ToastDurationSeconds = 9,
            DefaultGridSnap = true,
            GridSize = 32.0,
            ZoomStep = 0.2,
            ConfirmBeforeDelete = true,
            OpenPreviewOnDoubleClick = false,
            DefaultDroppedFileStorage = StorageMode.VaultManaged,
            MaxInlineTextPreviewKb = 512,
            VerboseLogging = true,
            AutoPlayMediaInPreview = true,
            MaxVoiceNoteMinutes = 30,
            EnableAiFeatures = true,
            EnableVoiceTranscription = false,
            EnableImageAndPdfOcr = true,
            EnableSmartSummariesAndRewrite = false,
            EnableLocalRagSearch = true,
            DefaultCanvasBackground = "GraphPaper",
            DefaultShowCodeLineNumbers = false,
            WrapCodeLines = true,
            DefaultCodeLanguage = "python",
            PreferredIdrakDevice = IdrakComputeDevice.Cuda,
            IdrakModelsDirectory = modelsDir,
            SendAgentNames = "agy,codex"
        };

        await using (ServiceProvider sp1 = await BuildInitializedProviderAsync())
        {
            ISettingsService settingsService = sp1.GetRequiredService<ISettingsService>();
            await settingsService.SaveAsync(custom);
            Assert.Equal(custom, settingsService.Current);
        }

        SqliteConnection.ClearAllPools();

        await using (ServiceProvider sp2 = await BuildInitializedProviderAsync())
        {
            ISettingsService reloadedService = sp2.GetRequiredService<ISettingsService>();
            AppSettings fromCurrent = reloadedService.Current;
            AppSettings fromLoad = await reloadedService.LoadAsync();

            Assert.Equal(custom, fromCurrent);
            Assert.Equal(custom, fromLoad);
            Assert.True(fromLoad.IsDarkTheme);
            Assert.False(fromLoad.DefaultRtlText);
            Assert.Equal(16.5, fromLoad.DefaultFontSize);
            Assert.True(fromLoad.DefaultGridSnap);
            Assert.Equal(32.0, fromLoad.GridSize);
            Assert.Equal(StorageMode.VaultManaged, fromLoad.DefaultDroppedFileStorage);
            Assert.True(fromLoad.EnableAiFeatures);
            Assert.False(fromLoad.EnableVoiceTranscription);
            Assert.True(fromLoad.EnableImageAndPdfOcr);
            Assert.False(fromLoad.EnableSmartSummariesAndRewrite);
            Assert.Equal("GraphPaper", fromLoad.DefaultCanvasBackground);
            Assert.False(fromLoad.DefaultShowCodeLineNumbers);
            Assert.True(fromLoad.WrapCodeLines);
            Assert.Equal("python", fromLoad.DefaultCodeLanguage);
            Assert.True(fromLoad.EnableLocalRagSearch);
            Assert.Equal(IdrakComputeDevice.Cuda, fromLoad.PreferredIdrakDevice);
            Assert.Equal(modelsDir, fromLoad.IdrakModelsDirectory);
        }
    }

    [Fact]
    public async Task SaveAsyncAndResetToDefaultsAsync_RaiseSettingsChangedAndResetPersistedState()
    {
        List<AppSettings> notifications = [];

        await using (ServiceProvider sp1 = await BuildInitializedProviderAsync())
        {
            ISettingsService settingsService = sp1.GetRequiredService<ISettingsService>();
            settingsService.SettingsChanged += notifications.Add;

            AppSettings updated = AppSettings.Default with
            {
                IsDarkTheme = true,
                DefaultGridSnap = true,
                DefaultDroppedFileStorage = StorageMode.VaultManaged,
                EnableAiFeatures = true,
                PreferredIdrakDevice = IdrakComputeDevice.Cuda
            };

            await settingsService.SaveAsync(updated);
            AppSettings reset = await settingsService.ResetToDefaultsAsync();

            Assert.Equal(2, notifications.Count);
            Assert.Equal(updated, notifications[0]);
            Assert.Equal(AppSettings.Default, notifications[1]);
            Assert.Equal(AppSettings.Default, reset);
            Assert.Equal(AppSettings.Default, settingsService.Current);
        }

        SqliteConnection.ClearAllPools();

        await using (ServiceProvider sp2 = await BuildInitializedProviderAsync())
        {
            ISettingsService reloadedService = sp2.GetRequiredService<ISettingsService>();
            Assert.Equal(AppSettings.Default, await reloadedService.LoadAsync());
        }
    }

    [Theory]
    [InlineData("{corrupt-json!!")]
    [InlineData("null")]
    [InlineData("")]
    public async Task LoadAsync_WhenStoredJsonIsCorruptOrNull_FallsBackGracefullyToDefaults(string storedPayload)
    {
        await using (ServiceProvider sp1 = await BuildInitializedProviderAsync())
        {
            ISettingsService settingsService = sp1.GetRequiredService<ISettingsService>();
            await settingsService.SaveAsync(AppSettings.Default with { IsDarkTheme = true, EnableAiFeatures = true });

            SqliteConnectionFactory connectionFactory = sp1.GetRequiredService<SqliteConnectionFactory>();
            await using SqliteConnection connection = await connectionFactory.CreateOpenConnectionAsync();
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value_json, updated_at)
                VALUES ('app_settings', @valueJson, @updatedAt)
                ON CONFLICT(key) DO UPDATE SET
                    value_json = excluded.value_json,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("@valueJson", storedPayload);
            cmd.Parameters.AddWithValue("@updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();

            AppSettings loaded = await settingsService.LoadAsync();
            Assert.Equal(AppSettings.Default, loaded);
            Assert.Equal(AppSettings.Default, settingsService.Current);
        }

        SqliteConnection.ClearAllPools();

        await using (ServiceProvider sp2 = await BuildInitializedProviderAsync())
        {
            ISettingsService freshService = sp2.GetRequiredService<ISettingsService>();
            Assert.Equal(AppSettings.Default, freshService.Current);
            Assert.Equal(AppSettings.Default, await freshService.LoadAsync());
        }
    }

    private async Task<ServiceProvider> BuildInitializedProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_options);

        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }
}
