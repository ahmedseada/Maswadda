using System.Windows;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Responsiveness;

/// <summary>
/// The owner's rule: nothing may ever stall or hang the window. The disk, the database, the clipboard, a shell and the tokenizer
/// hang here for two seconds; the window's thread goes on, and what was asked for still happens, in order.
/// </summary>
[Collection(PauseTests.Name)]
public sealed class NoFreezeTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ database

    [Fact]
    public void SavingCards_WhileTheDatabaseIsBusy_DoesNotStopTheWindow_AndKeepsOrderAndUndo() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        CanvasItemViewModel card = await OpenPadWithCardAsync(h, "first");

        Task saving = Task.CompletedTask;
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            Task free = await HoldDatabaseAsync(h);
            card.TextContent = "second";
            Task text = h.Board.SaveItemTextAsync(card);
            card.UpdatePositionFromDrag(777, 50, h.Clock.UtcNow);
            Task move = h.Board.SaveMovedItemsAsync([card]);
            card.TextContent = "third";
            saving = Task.WhenAll(text, move, h.Board.SaveItemTextAsync(card));
            Assert.False(saving.IsCompleted);
            await free;
            await saving;
        });
        AssertShort(pause);

        CanvasItem stored = (await h.Items.GetByIdAsync(card.Id))!;
        Assert.Equal(("third", 777.0), (stored.TextContent, stored.Bounds.X));

        // Three steps, in the order they were made.
        Assert.True(await h.Board.UndoAsync());
        Assert.Equal("second", (await h.Items.GetByIdAsync(card.Id))!.TextContent);
        Assert.True(await h.Board.UndoAsync());
        Assert.NotEqual(777.0, (await h.Items.GetByIdAsync(card.Id))!.Bounds.X);
        Assert.True(await h.Board.UndoAsync());
        Assert.Equal("first", (await h.Items.GetByIdAsync(card.Id))!.TextContent);
        Assert.Equal("first", h.Board.Items.Single().TextContent);
    });

    [Fact]
    public void ManyCards_Search_AndOpeningAPad_DoNotStopTheWindow() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        await OpenPadWithCardAsync(h, "first");
        Board other = await h.CreatePadAsync("Other");
        await h.Items.SaveBatchAsync([.. Enumerable.Range(0, 300).Select(i => CanvasItem.Create(
            other.Id, CanvasItemType.Text, "Card " + i, CanvasRect.Create(i, i, 200, 100), StorageMode.Inline, h.Clock.UtcNow, textContent: new string('a', 500)))]);

        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            Task free = await HoldDatabaseAsync(h);
            Task save = h.Items.SaveAsync(CanvasItem.Create(other.Id, CanvasItemType.Text, "Late", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, h.Clock.UtcNow));
            Task<IReadOnlyList<SearchMatch>> search = h.Items.SearchAsync("Late");
            Task<BoardSnapshot?> load = h.Workspace.LoadBoardAsync(other.Id);
            await free;
            await save;
            Assert.Single(await search);                      // a read sees what was asked to be written before it
            Assert.Equal(301, (await load)!.Items.Count);
        });
        AssertShort(pause);
    });

    [Fact]
    public void ACardMadeWhileAnotherPadOpens_StaysOnItsPad() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        CanvasItemViewModel first = await OpenPadWithCardAsync(h, "first");
        Guid home = first.BoardId;
        Board other = await h.CreatePadAsync("Other");
        BoardSnapshot otherPad = (await h.Workspace.LoadBoardAsync(other.Id))!;

        Task free = await HoldDatabaseAsync(h);
        Task<CanvasItemViewModel?> making = h.Board.CreateTextNoteAtAsync(10, 10, initialText: "late");
        h.Board.LoadSnapshot(otherPad);
        await free;
        await making;

        Assert.Empty(h.Board.Items);
        Assert.Null(h.Board.PrimarySelectedItem);
        Assert.Equal(2, (await h.Items.GetByBoardIdAsync(home)).Count);
        Assert.False(h.Board.CanUndo);                        // the step belongs to the first pad
        h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync(home))!);
        Assert.True(await h.Board.UndoAsync());
        Assert.Single(await h.Items.GetByBoardIdAsync(home));
    });

    [Fact]
    public void AListRow_GetsTheCursorAtOnce_WhileTheSaveWaits() => HiddenDesktop.Run(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        var list = (StructuredListElementViewModel)await OpenPadWithCardAsync(h, "one", CanvasItemType.BulletList);
        var chrome = new ElementChrome { DataContext = list };
        var window = new Window { Resources = ElementScreen.LoadResources("Light"), Content = ElementScreen.Host(chrome), Width = 700, Height = 600 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        ((AsyncRelayCommand)list.AddRowCommand).Execute(null);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "two");
        Task free = await HoldDatabaseAsync(h);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.TypeAsync(window, "three");
        Assert.False(free.IsCompleted);
        Assert.Equal(["one", "two", "three"], list.Rows.Select(r => r.Text));
        await list.CommitEditsAsync();
        Assert.Equal("one\ntwo\nthree", (await h.Items.GetByIdAsync(list.Id))!.TextContent);
        await free;
        window.Close();
    });

    [Fact]
    public void Closing_WaitsForSavesThatNobodyWaitsFor() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        CanvasItemViewModel card = await OpenPadWithCardAsync(h, "first");
        Task free = await HoldDatabaseAsync(h);
        card.TextContent = "last words";
        _ = h.Board.SaveItemTextAsync(card);
        Task closing = h.Services.GetRequiredService<IPendingWrites>().WhenWrittenAsync();
        Assert.False(closing.IsCompleted);
        await closing;
        await using SqliteConnection plain = new($"Data Source={DatabaseOf(h)};Pooling=False");
        await plain.OpenAsync();
        await using SqliteCommand count = plain.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM canvas_items WHERE text_content = 'last words'";
        Assert.Equal(1L, await count.ExecuteScalarAsync());
        await free;
    });

    [Fact]
    public async Task ALateOlderSave_NeverReplacesANewerOne()
    {
        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaNoFreeze_{Guid.NewGuid():N}");
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = root });
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        var items = provider.GetRequiredService<ICanvasItemRepository>();
        Board pad = Board.Create("Pad", null, DateTimeOffset.UnixEpoch);
        await provider.GetRequiredService<IBoardRepository>().SaveAsync(pad);
        CanvasItem card = CanvasItem.Create(pad.Id, CanvasItemType.Text, "Card", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UnixEpoch);
        var saves = new List<Task>();
        for (int i = 0; i < 200; i++)
        {
            card.UpdateText("text " + i, DateTimeOffset.UnixEpoch);
            saves.Add(items.SaveAsync(card)); // the same object goes on changing while it is written
        }

        Assert.Equal("text 199", (await items.GetByIdAsync(card.Id))!.TextContent);
        await Task.WhenAll(saves);
        SqliteConnection.ClearAllPools();
    }

    // ------------------------------------------------------------------ disk

    [Fact]
    public void CardsOnADriveThatIsGone_DoNotStopTheWindow_AndHearTheAnswerLater() => ElementScreen.OnUi(async () =>
    {
        using var disk = new GoneDrive();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Pad");
        await h.Items.SaveBatchAsync([.. Enumerable.Range(0, 40).Select(i => CanvasItem.Create(
            pad.Id, CanvasItemType.File, "File " + i, CanvasRect.Create(i, i, 200, 100), StorageMode.ExternalLinked, h.Clock.UtcNow, filePath: disk.Path($"file{i}.bin")))]);

        BoardSnapshot snapshot = (await h.Workspace.LoadBoardAsync(pad.Id))!;
        var told = new List<string?>();
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            h.Board.LoadSnapshot(snapshot);
            CanvasItemViewModel first = h.Board.Items[0];
            first.PropertyChanged += (_, e) => told.Add(e.PropertyName);
            Assert.All(h.Board.Items, i => Assert.True(i.HasFileOnDisk));   // nobody is told "missing" before it is known
            h.Board.SelectAll();
            h.Main.Preview.Open(first);
            for (int i = 0; i < 100 && !told.Contains(nameof(CanvasItemViewModel.HasFileOnDisk)); i++)
            {
                await Task.Delay(100);
            }

            Assert.False(first.HasFileOnDisk);
        });
        Assert.Contains(nameof(CanvasItemViewModel.HasFileOnDisk), told);
        AssertShort(pause);
        Assert.InRange(disk.MostAtOnce, 1, 2); // the first question, and then one at a time: not a thread for every card
    });

    [Fact]
    public void ALocalFile_IsAnsweredAtOnce()
    {
        string file = Path.GetTempFileName();
        Assert.True(QuickDisk.FileExists(file));
        File.Delete(file);
        Assert.False(QuickDisk.FileExists(file));
        Assert.False(QuickDisk.FileExists(null));
        Assert.True(QuickDisk.FolderExists(Path.GetTempPath()));
    }

    // ------------------------------------------------------------------ clipboard

    [Fact]
    public void AClipboardThatIsHeld_DoesNotStopTheWindow_AndKeepsTheOrder() => ElementScreen.OnUi(async () =>
    {
        var order = new List<int>();
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            Task<bool> first = ClipboardThread.Shared.RunAsync(() =>
            {
                Thread.Sleep(UiPause.Hang);
                order.Add(1);
                return true;
            });
            Task<bool> second = ClipboardThread.Shared.RunAsync(() =>
            {
                order.Add(2);
                return true;
            });
            await Task.WhenAll(first, second);
        });
        Assert.Equal([1, 2], order);
        AssertShort(pause);
    });

    // ------------------------------------------------------------------ terminal

    [Fact]
    public void AShellThatStartsSlowly_DoesNotStopTheWindow_AndGetsWhatWasTyped() => ElementScreen.OnUi(async () =>
    {
        var factory = new SlowShells();
        using var session = new TerminalSession(new ShellProfile(TerminalShellKind.Cmd, "Command Prompt", "cmd", "cmd.exe", string.Empty), Path.GetTempPath(), factory);
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            session.Start();
            Assert.True(session.IsRunning);
            session.Write("a");
            session.Write("b\r");
            session.Resize(90, 20);
            await factory.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            for (int i = 0; i < 100 && factory.Typed.Length < 3; i++)
            {
                await Task.Delay(20);
            }
        });
        AssertShort(pause);
        Assert.Equal("ab\r", factory.Typed);
        Assert.Equal((90, 20), factory.Size);
    });

    [Fact]
    public void AFolderOnADriveThatIsGone_DoesNotStopTheTerminal() => ElementScreen.OnUi(async () =>
    {
        using var disk = new GoneDrive();
        TimeSpan pause = await UiPause.LongestAsync(() =>
        {
            Assert.Equal(disk.Path("work"), TerminalSessionService.ResolveWorkingDirectory(disk.Path("work")));
            return Task.CompletedTask;
        });
        AssertShort(pause);
    });

    // ------------------------------------------------------------------ tokens

    [Fact]
    public void SelectingALongCard_CountsItsTokensElsewhere() => ElementScreen.OnUi(async () =>
    {
        var tokens = new SlowTokens();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(tokens: tokens);
        CanvasItemViewModel card = await OpenPadWithCardAsync(h, new string('a', 100_000));
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            h.Board.SelectItem(card, additive: false);
            for (int i = 0; i < 200 && h.Board.SelectionTokenCount == 0; i++)
            {
                await Task.Delay(50);
            }
        });
        Assert.InRange(h.Board.SelectionTokenCount, 100_000, 100_100);
        AssertShort(pause);
    });

    private void AssertShort(TimeSpan pause)
    {
        output.WriteLine($"longest pause {pause.TotalMilliseconds:0} ms");
        Assert.InRange(pause, TimeSpan.Zero, UiPause.Allowed);
    }

    // ------------------------------------------------------------------ stand-ins

    private static async Task<CanvasItemViewModel> OpenPadWithCardAsync(PadWorkspaceHarness h, string text, CanvasItemType type = CanvasItemType.Text)
    {
        Board pad = await h.CreatePadAsync("Pad");
        await h.Items.SaveAsync(CanvasItem.Create(pad.Id, type, "Card", CanvasRect.Create(50, 50, 200, 100), StorageMode.Inline, h.Clock.UtcNow, textContent: text));
        h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync(pad.Id))!);
        return h.Board.Items.Single();
    }

    private static string DatabaseOf(PadWorkspaceHarness h) => h.Services.GetRequiredService<SqliteConnectionFactory>().DatabasePath;

    /// <summary>Another program writes to the database for two seconds: everybody else who wants to write waits. Gives the end of it.</summary>
    private static async Task<Task> HoldDatabaseAsync(PadWorkspaceHarness h)
    {
        var held = new TaskCompletionSource();
        Task free = Task.Run(async () =>
        {
            await using SqliteConnection other = new($"Data Source={DatabaseOf(h)};Pooling=False");
            await other.OpenAsync();
            await using SqliteCommand begin = other.CreateCommand();
            begin.CommandText = "BEGIN IMMEDIATE";
            await begin.ExecuteNonQueryAsync();
            held.SetResult();
            await Task.Delay(UiPause.Hang);
            await using SqliteCommand end = other.CreateCommand();
            end.CommandText = "COMMIT";
            await end.ExecuteNonQueryAsync();
        });
        await await Task.WhenAny(held.Task, free);
        return free;
    }

    /// <summary>A network drive that is gone: each question takes two seconds, and the answer is no.</summary>
    private sealed class GoneDrive : IDisposable
    {
        private readonly string _root = $@"\\maswadda-gone\{Guid.NewGuid():N}\";
        private int _now;

        public GoneDrive() => QuickDisk.StandIn = path =>
        {
            if (!path.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            int now = Interlocked.Increment(ref _now);
            MostAtOnce = Math.Max(MostAtOnce, now);
            Thread.Sleep(UiPause.Hang);
            Interlocked.Decrement(ref _now);
            return false;
        };

        public int MostAtOnce { get; private set; }

        public string Path(string name) => _root + name;

        public void Dispose() => QuickDisk.StandIn = null;
    }

    private sealed class SlowShells : IPseudoTerminalFactory, IPseudoTerminal
    {
        public TaskCompletionSource Started { get; } = new();

        public string Typed { get; private set; } = string.Empty;

        public (int Columns, int Rows) Size { get; private set; }

        public int ProcessId => 0;

        public event Action<byte[], int>? OutputReceived
        {
            add { }
            remove { }
        }

        public event Action<int>? Exited
        {
            add { }
            remove { }
        }

        public IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows)
        {
            Size = (columns, rows);
            Thread.Sleep(UiPause.Hang);
            return this;
        }

        public void StartReading() => Started.TrySetResult();

        public void Write(byte[] data) => Typed += System.Text.Encoding.UTF8.GetString(data);

        public void Resize(short columns, short rows) => Size = (columns, rows);

        public void Dispose()
        {
        }
    }

    private sealed class SlowTokens : ITokenCounterPort
    {
        public TokenBudgetEstimate? EstimateTokens(IReadOnlyList<string> texts)
        {
            if (texts.Count > 0)
            {
                Thread.Sleep(UiPause.Hang);
            }

            return new TokenBudgetEstimate(texts.Sum(t => t.Length), 2048, "slow");
        }
    }
}
