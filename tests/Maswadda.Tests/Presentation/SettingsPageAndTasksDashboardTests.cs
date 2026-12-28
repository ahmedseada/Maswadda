using System.Reflection;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Ai;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Presentation;

[Trait("Category", "Presentation")]
public sealed class SettingsPageAndTasksDashboardTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaB2Tests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort: a pooled handle can outlive the test briefly.
        }
    }

    // ------------------------------------------------------------------ number box validation

    [Theory]
    [InlineData("16", true, 16.0)]
    [InlineData(" 24 ", true, 24.0)]
    [InlineData("8", true, 8.0)]
    [InlineData("96", true, 96.0)]
    [InlineData("1", false, 0.0)]
    [InlineData("200", false, 0.0)]
    [InlineData("16.5", false, 0.0)]
    [InlineData("abc", false, 0.0)]
    [InlineData("", false, 0.0)]
    public void NumberRange_GridSize_ValidatesWholeNumbersInRange(string text, bool ok, double expected)
    {
        var range = new NumberRange(8, 96, WholeNumber: true, Unit: "px");

        bool parsed = range.TryParse(text, out double value, out string? error);

        Assert.Equal(ok, parsed);
        if (ok)
        {
            Assert.Equal(expected, value);
            Assert.Null(error);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }

    [Theory]
    [InlineData("0.2", true, 0.2)]
    [InlineData("0,2", true, 0.2)]
    [InlineData(".15", true, 0.15)]
    [InlineData("0.123", true, 0.12)]
    [InlineData("0.", false, 0.0)]
    [InlineData("0.7", false, 0.0)]
    [InlineData("-1", false, 0.0)]
    public void NumberRange_ZoomStep_AcceptsDecimalsWithEitherSeparator(string text, bool ok, double expected)
    {
        var range = new NumberRange(0.05, 0.5, Decimals: 2);

        bool parsed = range.TryParse(text, out double value, out string? error);

        Assert.Equal(ok, parsed);
        if (ok)
        {
            Assert.Equal(expected, value, 6);
        }
        else
        {
            Assert.NotNull(error);
        }
    }

    [Fact]
    public async Task NumberSettingRow_TypingNeverWrites_CommitValidatesOnce()
    {
        double stored = 24;
        int writes = 0;
        var row = new NumberSettingRow("GridSize", "Snap grid size", string.Empty, new NumberRange(8, 96, WholeNumber: true),
            () => stored, v => { stored = v; writes++; return Task.CompletedTask; });

        // Typing "1" on the way to "16": nothing is clamped or written.
        row.Text = "1";
        Assert.Equal("1", row.Text);
        Assert.Equal(0, writes);

        row.Text = "16";
        Assert.True(await row.CommitAsync());
        Assert.Equal(16, stored);
        Assert.Equal(1, writes);
        Assert.False(row.HasError);

        // An invalid commit shows an error, keeps the text for fixing, and writes nothing.
        row.Text = "4";
        Assert.False(await row.CommitAsync());
        Assert.True(row.HasError);
        Assert.Equal("4", row.Text);
        Assert.Equal(16, stored);

        // Editing clears the error; Revert shows the stored value again.
        row.Text = "5";
        Assert.False(row.HasError);
        row.Revert();
        Assert.Equal("16", row.Text);
    }

    // ------------------------------------------------------------------ catalog

    [Fact]
    public void SettingsCatalog_KeysAreUnique_AndValueSettingsMapToAppSettingsProperties()
    {
        Assert.Equal(SettingsCatalog.All.Count, SettingsCatalog.All.Select(d => d.Key).Distinct(StringComparer.Ordinal).Count());

        HashSet<string> properties = typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach (SettingDescriptor descriptor in SettingsCatalog.All.Where(d => d is not ActionSettingDescriptor and not InfoSettingDescriptor))
        {
            Assert.Contains(descriptor.Key, properties);
        }

        // Every category has at least one row; the five dead settings are either wired (present) or gone.
        foreach (SettingCategory category in Enum.GetValues<SettingCategory>())
        {
            Assert.Contains(SettingsCatalog.All, d => d.Category == category);
        }

        Assert.DoesNotContain("EnableSemanticAutoConnect", properties);
        Assert.NotNull(SettingsCatalog.Find(nameof(AppSettings.DefaultFontSize)));
        Assert.NotNull(SettingsCatalog.Find(nameof(AppSettings.MaxInlineTextPreviewKb)));
        Assert.NotNull(SettingsCatalog.Find(nameof(AppSettings.VerboseLogging)));
        Assert.NotNull(SettingsCatalog.Find(nameof(AppSettings.MaxVoiceNoteMinutes)));
    }

    [Fact]
    public void SettingsCatalog_SearchMatchesLabelsDescriptionsAndKeywords()
    {
        SettingDescriptor grid = SettingsCatalog.Find(nameof(AppSettings.GridSize))!;
        Assert.True(grid.Matches("snap"));
        Assert.True(grid.Matches("GRID size"));
        Assert.False(grid.Matches("dracula"));

        Assert.True(SettingsCatalog.Find(nameof(AppSettings.Theme))!.Matches("dark"));
        Assert.True(SettingsCatalog.Find(nameof(AppSettings.VerboseLogging))!.Matches("debug logs"));
    }

    [Fact]
    public void SettingsViewModel_SearchFiltersAcrossCategories_AndReportsNoResults()
    {
        SettingsViewModel vm = CreateSettingsViewModel(new MemorySettingsService());

        vm.SearchText = "grid";
        Assert.True(vm.IsSearching);
        Assert.Contains(vm.VisibleSections, s => s.Title == "Canvas");
        Assert.Contains(vm.VisibleSections, s => s.Title == "Pads");
        Assert.All(vm.VisibleSections.SelectMany(s => s.Rows), r => Assert.True(r.Descriptor!.Matches("grid", r.Descriptor.Category.ToString()) || r.Descriptor.Matches("grid")));

        vm.SearchText = "zzzz-no-such-setting";
        Assert.True(vm.HasNoResults);
        Assert.Empty(vm.VisibleSections);

        vm.ClearSearchCommand.Execute(null);
        Assert.False(vm.IsSearching);
        Assert.NotEmpty(vm.VisibleSections);
    }

    // ------------------------------------------------------------------ persistence round trip

    [Fact]
    public async Task SettingsPage_ChangesPersistToSqlite_AndReloadOnRestart()
    {
        var options = new MaswaddaStorageOptions { DataDirectory = _tempRoot };

        await using (ServiceProvider first = await BuildProviderAsync(options))
        {
            ISettingsService service = first.GetRequiredService<ISettingsService>();
            SettingsViewModel vm = CreateSettingsViewModel(service);

            Assert.True(await vm.SetValueAsync(nameof(AppSettings.GridSize), "16"));
            Assert.True(await vm.SetValueAsync(nameof(AppSettings.ZoomStep), "0.2"));
            Assert.True(await vm.SetValueAsync(nameof(AppSettings.Theme), AppTheme.Dracula));
            Assert.True(await vm.SetValueAsync(nameof(AppSettings.DefaultShowCodeLineNumbers), false));
            Assert.True(await vm.SetValueAsync(nameof(AppSettings.DefaultCanvasBackground), "Dots"));
            Assert.True(await vm.SetValueAsync(nameof(AppSettings.DefaultCodeLanguage), "python"));
            Assert.True(await vm.SetValueAsync(nameof(AppSettings.MaxVoiceNoteMinutes), 3));
            Assert.True(await vm.SetValueAsync(nameof(AppSettings.VerboseLogging), true));
            Assert.False(await vm.SetValueAsync(nameof(AppSettings.GridSize), "2"));
        }

        SqliteConnection.ClearAllPools();

        await using ServiceProvider second = await BuildProviderAsync(options);
        AppSettings reloaded = second.GetRequiredService<ISettingsService>().Current;
        Assert.Equal(16, reloaded.GridSize);
        Assert.Equal(0.2, reloaded.ZoomStep, 6);
        Assert.Equal(AppTheme.Dracula, reloaded.Theme);
        Assert.False(reloaded.DefaultShowCodeLineNumbers);
        Assert.Equal("Dots", reloaded.DefaultCanvasBackground);
        Assert.Equal("python", reloaded.DefaultCodeLanguage);
        Assert.Equal(3, reloaded.MaxVoiceNoteMinutes);
        Assert.True(reloaded.VerboseLogging);

        // A fresh page shows the reloaded values in its rows.
        SettingsViewModel reopened = CreateSettingsViewModel(second.GetRequiredService<ISettingsService>());
        Assert.Equal("16", ((NumberSettingRow)reopened.FindRow(nameof(AppSettings.GridSize))!).Text);
        Assert.Equal(AppTheme.Dracula, ((ChoiceSettingRow)reopened.FindRow(nameof(AppSettings.Theme))!).Value);
        Assert.False(((ToggleSettingRow)reopened.FindRow(nameof(AppSettings.DefaultShowCodeLineNumbers))!).Value);
    }

    [Fact]
    public async Task EveryCatalogSetting_RoundTripsThroughSqlite()
    {
        var options = new MaswaddaStorageOptions { DataDirectory = _tempRoot };
        AppSettings changed = AppSettings.Default;
        var expected = new Dictionary<string, object?>();
        foreach (SettingDescriptor descriptor in SettingsCatalog.All)
        {
            switch (descriptor)
            {
                case ToggleSettingDescriptor t:
                    changed = t.Set(changed, !t.DefaultValue());
                    expected[t.Key] = !t.DefaultValue();
                    break;
                case NumberSettingDescriptor n:
                    double value = Math.Abs(n.Range.Max - n.DefaultValue()) > 1e-9 ? n.Range.Max : n.Range.Min;
                    changed = n.Set(changed, value);
                    expected[n.Key] = value;
                    break;
                case ChoiceSettingDescriptor c:
                    // The microphones listed depend on the PC; the catalog itself has only the default one.
                    object option = c.Key == nameof(AppSettings.MicrophoneName) ? "USB Headset" : c.Options.Last(o => !Equals(o.Value, c.DefaultValue())).Value;
                    changed = c.Set(changed, option);
                    expected[c.Key] = option;
                    break;
                case TextSettingDescriptor x:
                    // The voice hotkey only accepts a real key chord, and the agent a command name; every other text setting takes free text.
                    string sample = x.Key switch { nameof(AppSettings.VoiceHotkey) => "Alt+V", nameof(AppSettings.DefaultAgentCommand) => "agy", _ => "C:\\Some Folder" };
                    changed = x.Set(changed, sample);
                    expected[x.Key] = sample;
                    break;
            }
        }

        await using (ServiceProvider first = await BuildProviderAsync(options))
        {
            await first.GetRequiredService<ISettingsService>().SaveAsync(changed);
        }

        SqliteConnection.ClearAllPools();
        await using ServiceProvider second = await BuildProviderAsync(options);
        AppSettings reloaded = second.GetRequiredService<ISettingsService>().Current;
        foreach (SettingDescriptor descriptor in SettingsCatalog.All)
        {
            object? actual = descriptor switch
            {
                ToggleSettingDescriptor t => t.Get(reloaded),
                NumberSettingDescriptor n => n.Get(reloaded),
                ChoiceSettingDescriptor c => c.Get(reloaded),
                TextSettingDescriptor x => x.Get(reloaded),
                _ => null
            };

            if (expected.TryGetValue(descriptor.Key, out object? want))
            {
                Assert.True(Equals(want, actual), $"{descriptor.Key}: expected {want}, got {actual}");
            }
        }
    }

    [Fact]
    public async Task NewPads_TakeBackgroundAndSnapDefaultsFromSettings()
    {
        var options = new MaswaddaStorageOptions { DataDirectory = _tempRoot };
        await using ServiceProvider sp = await BuildProviderAsync(options);
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(settings.Current with { DefaultCanvasBackground = "GraphPaper", DefaultGridSnap = true });
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();

        Board created = await workspace.CreateBoardAsync("Defaults");
        Board? stored = (await workspace.LoadBoardAsync(created.Id))?.Board;

        Assert.NotNull(stored);
        Assert.Equal("GraphPaper", stored.CanvasBackgroundStyle);
        Assert.True(stored.IsGridSnapEnabled);

        // Targeted background save leaves the pad's other columns alone.
        stored.MoveToFolder(null, DateTimeOffset.UtcNow);
        await workspace.SetCanvasBackgroundAsync(created.Id, "Lined");
        Board? after = (await workspace.LoadBoardAsync(created.Id))?.Board;
        Assert.Equal("Lined", after!.CanvasBackgroundStyle);
        Assert.True(after.IsGridSnapEnabled);
        Assert.Equal("Defaults", after.Title);
    }

    // ------------------------------------------------------------------ tasks dashboard

    [Fact]
    public void TaskListText_ParsesRows_AndTicksOneRowWithoutTouchingOthers()
    {
        const string text = "[ ] Plan scope\n\n[x] Set up repo\r\n- [ ] Markdown row\nPlain line";

        IReadOnlyList<TaskListRow> rows = TaskListText.Parse(text);

        Assert.Equal(4, rows.Count);
        Assert.Equal(new TaskListRow(0, "Plan scope", false), rows[0]);
        Assert.Equal(new TaskListRow(1, "Set up repo", true), rows[1]);
        Assert.Equal(new TaskListRow(2, "Markdown row", false), rows[2]);
        Assert.Equal(new TaskListRow(3, "Plain line", false), rows[3]);

        string ticked = TaskListText.SetRowDone(text, 2, done: true);
        IReadOnlyList<TaskListRow> after = TaskListText.Parse(ticked);
        Assert.True(after[2].IsDone);
        Assert.False(after[0].IsDone);
        Assert.True(after[1].IsDone);
        Assert.Throws<ArgumentOutOfRangeException>(() => TaskListText.SetRowDone(text, 9, true));
    }

    [Fact]
    public async Task TaskDashboard_ListsTasksAcrossAllPads_AndChecksThemOffInStorage()
    {
        var options = new MaswaddaStorageOptions { DataDirectory = _tempRoot };
        await using ServiceProvider sp = await BuildProviderAsync(options);
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository items = sp.GetRequiredService<ICanvasItemRepository>();
        TaskDashboardService dashboardService = sp.GetRequiredService<TaskDashboardService>();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        Board padA = await workspace.CreateBoardAsync("Pad A");
        Board padB = await workspace.CreateBoardAsync("Pad B");
        await workspace.CreateBoardAsync("Pad without tasks");

        CanvasItem doneNote = CanvasItem.Create(padA.Id, CanvasItemType.Text, "Write intro", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, now, isTask: true, isTaskDone: true);
        CanvasItem checklist = CanvasItem.Create(padA.Id, CanvasItemType.TaskList, "Checklist", CanvasRect.Create(0, 200, 200, 100), StorageMode.Inline, now, textContent: "[ ] Buy milk\n[x] Call Sam");
        CanvasItem plainNote = CanvasItem.Create(padA.Id, CanvasItemType.Text, "Not a task", CanvasRect.Create(300, 0, 200, 100), StorageMode.Inline, now);
        CanvasItem openCode = CanvasItem.Create(padB.Id, CanvasItemType.Code, "Fix bug", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, now, isTask: true);
        await items.SaveBatchAsync([doneNote, checklist, plainNote, openCode]);

        TaskDashboard dashboard = await dashboardService.LoadAsync();

        Assert.Equal(2, dashboard.Pads.Count);
        Assert.Equal(4, dashboard.TotalCount);
        Assert.Equal(2, dashboard.DoneCount);
        Assert.Equal(2, dashboard.OpenCount);
        PadTaskGroup a = dashboard.Pads.Single(p => p.BoardId == padA.Id);
        Assert.Equal("Pad A", a.BoardTitle);
        Assert.Equal(3, a.TotalCount);
        Assert.Contains(a.Tasks, t => t.Kind == TaskEntryKind.ChecklistRow && t.Text == "Buy milk" && !t.IsDone && t.CardTitle == "Checklist");
        Assert.DoesNotContain(a.Tasks, t => t.ItemId == plainNote.Id);

        // Tick a checklist row and a card task; both are written to the cards.
        TaskEntry milk = a.Tasks.Single(t => t.Text == "Buy milk");
        CanvasItem? updatedList = await dashboardService.SetDoneAsync(milk, done: true);
        Assert.NotNull(updatedList);
        Assert.Equal("[x] Buy milk\n[x] Call Sam", (await items.GetByIdAsync(checklist.Id))!.TextContent);

        TaskEntry bug = dashboard.Pads.Single(p => p.BoardId == padB.Id).Tasks.Single();
        await dashboardService.SetDoneAsync(bug, done: true);
        Assert.True((await items.GetByIdAsync(openCode.Id))!.IsTaskDone);

        TaskDashboard after = await dashboardService.LoadAsync();
        Assert.Equal(4, after.DoneCount);
        Assert.Equal(0, after.OpenCount);
    }

    [Fact]
    public async Task TaskDashboard_TicksATaskInAPhase_AndOffersNoStepsUnderIt()
    {
        await using ServiceProvider sp = await BuildProviderAsync(new MaswaddaStorageOptions { DataDirectory = _tempRoot });
        ICanvasItemRepository items = sp.GetRequiredService<ICanvasItemRepository>();
        TaskDashboardService dashboard = sp.GetRequiredService<TaskDashboardService>();
        Board pad = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync("Pad");
        CanvasItem card = CanvasItem.Create(pad.Id, CanvasItemType.Phases, "App", CanvasRect.Create(0, 0, 500, 280), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: "[done] Plan\n   [x] Ask\nBuild\n   [ ] Code\n   [ ] Try");
        await items.SaveBatchAsync([card]);

        TaskEntry code = Assert.Single((await dashboard.LoadAsync()).Pads).Tasks.Single(t => t.Text == "Code");
        Assert.Equal((CanvasItemType.Phases, "App"), (code.ItemType, code.CardTitle));
        Assert.False(Maswadda.App.Proposals.TaskStepsProposal.IsFor(code));
        Assert.True(Maswadda.App.Proposals.TaskStepsProposal.IsFor(code with { ItemType = CanvasItemType.TaskList }));
        Assert.NotNull(await dashboard.SetDoneAsync(code, done: true));
        Assert.Equal("1. [done] Plan\n   [x] Ask\n2. [now] Build\n   [x] Code\n   [ ] Try", Maswadda.Application.Elements.PhasesElementCore.Load((await items.GetByIdAsync(card.Id))!.TextContent).ToPlainText());
        Assert.Null(await dashboard.SetDoneAsync(code with { RowIndex = 9 }, done: true));
    }

    // ------------------------------------------------------------------ canvas backgrounds

    [Fact]
    public void CanvasBackgroundPresets_ResolveAndTileSizing()
    {
        Assert.Equal("Doodle", CanvasBackgroundPresets.Resolve(null).Id);
        Assert.Equal("Doodle", CanvasBackgroundPresets.Resolve("no-such-style").Id);
        Assert.Equal("GraphPaper", CanvasBackgroundPresets.Resolve("graphpaper").Id);
        Assert.True(CanvasBackgroundPresets.Resolve("Solid").IsSolid);
        Assert.Equal(CanvasBackgroundPresets.All.Count, CanvasBackgroundPresets.All.Select(p => p.Id).Distinct().Count());

        // The Grid pattern follows the snap size so it lines up with snapping.
        Assert.Equal(24, CanvasBackgroundPresets.Resolve("Grid").WorldTileSize(24));

        // Zoomed far out, the tile doubles (stays on real grid lines) instead of turning into noise.
        Assert.Equal(24, CanvasBackgroundPresets.ScreenTilePixels(24, 1.0));
        Assert.Equal(12, CanvasBackgroundPresets.ScreenTilePixels(24, 0.25));
        Assert.True(CanvasBackgroundPresets.ScreenTilePixels(24, 0.1) >= CanvasBackgroundPresets.MinimumTilePixels);

        System.Windows.Rect viewport = CanvasBackgroundPresets.AnchoredViewport(50, -10, 24);
        Assert.Equal(2, viewport.X);
        Assert.Equal(-10, viewport.Y);
    }

    // ------------------------------------------------------------------ helpers

    private static SettingsViewModel CreateSettingsViewModel(ISettingsService service) =>
        new(service, new NoOpAiServices(), new FakeShellLauncher(), new SyncBus(), new SilentNotifications(), NullLogger<SettingsViewModel>.Instance);

    private static async Task<ServiceProvider> BuildProviderAsync(MaswaddaStorageOptions options)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(options);
        services.AddSingleton<IClipboardPort>(new FakeClipboardPort());
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }

    private sealed class MemorySettingsService : ISettingsService
    {
        public AppSettings Current { get; private set; } = AppSettings.Default;

        public event Action<AppSettings>? SettingsChanged;

        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            SettingsChanged?.Invoke(settings);
            return Task.CompletedTask;
        }

        public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
        {
            Current = AppSettings.Default;
            SettingsChanged?.Invoke(Current);
            return Task.FromResult(Current);
        }
    }

    private sealed class SyncBus : IUiDeliveryBus
    {
        private readonly TestThread? _window = TestThread.OfThisTest;

        public void Post<TMessage>(TMessage message) where TMessage : class
        {
        }

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => Task.CompletedTask;

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => _window.DoAsync(uiAction, ct);

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new Noop();

        private sealed class Noop : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class SilentNotifications : INotificationCenter
    {
        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
        {
        }

        public void ReportCrash(string context, Exception exception) => throw new InvalidOperationException(context, exception);
    }
}
