using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Sharing;
using Maswadda.Application.Todos;
using Maswadda.Application.Validation;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Git;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Todos;

/// <summary>The TODO Finder card: it reads only on a click or a new folder, keeps nothing of what it found, and never stops the window.</summary>
[Collection(PauseTests.Name)]
public sealed class TodoFinderCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private readonly GitSandbox _folder = new(init: false);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, withAppServices: true, tools: new ElementTools(dialogs: _dialogs));
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        _folder.Dispose();
    }

    [Fact]
    public void APastedPath_IsRead_AndAClickOpensTheLine() => HiddenDesktop.Run(async () =>
    {
        Fill();
        var card = (TodoFinderElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.TodoFinder, new Point(100, 100), new NewCardTests.NoAnswers()))!;
        List<(string Path, int Line)> opened = [];
        card.OpenFile = (path, line) =>
        {
            opened.Add((path, line));
            return Task.CompletedTask;
        };
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        await HiddenDesktop.TypeAsync(window, "nothing");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Contains("full path", card.Notice, StringComparison.Ordinal);
        card.Typed = $"\"{_folder.Path}\"";
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await Eventually.TrueAsync(() => card.HasFolder);
        await card.Following;
        await HiddenDesktop.SettleAsync();
        Assert.Equal("3 in 2 files", card.Status);
        Assert.Equal(["src/a.cs", "TODO one", "FIXME two", "web/b.js", "HACK three"], card.Rows.Select(r => r is TodoFileRow f ? f.File : ((TodoHitRow)r).Text));

        Button line = SmallCard.In<Button>(chrome).Single(b => b.DataContext is TodoHitRow { Line: 3 });
        line.Command.Execute(line.CommandParameter);
        Assert.Equal([(Path.Combine(_folder.Path, "src", "a.cs"), 3)], opened);

        card.Filter = "three";
        Assert.Equal((2, "1 of 3"), (card.Rows.Count, card.Status));
        card.Filter = "A.CS";
        Assert.Equal((3, "2 of 3"), (card.Rows.Count, card.Status));
        string stored = (await _h.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.DoesNotContain("one", stored, StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public async Task LoadingUndoAndCopying_ReadNothing_AndReadAgainFindsWhatChanged()
    {
        Fill();
        TodoFinderElementViewModel card = await AddAsync(_folder.Path);
        await Task.Delay(300);
        Assert.True(card.IsWaiting);
        Assert.Empty(card.Rows);
        await FindAsync(card);
        Assert.Equal(5, card.Rows.Count);
        _folder.Write("src/a.cs", "nothing");
        await FindAsync(card);
        Assert.Equal(2, card.Rows.Count);

        await card.SetWordsAsync("three");
        await card.Following;
        Assert.Equal("three", Assert.Single(card.Rows.OfType<TodoHitRow>()).Text);
        Assert.True(await _h.Board.UndoAsync());
        Assert.True(card.IsWaiting);
        Assert.Empty(card.Rows);
        Assert.Equal(TodoWords.Default, TodoFinderElementCore.Load(card.Model.TextContent).Words);
    }

    [Fact]
    public async Task ALine_BecomesATask_AndTheFileStays()
    {
        Fill();
        TodoFinderElementViewModel card = await AddAsync(_folder.Path);
        await FindAsync(card);
        TodoHitRow row = card.Rows.OfType<TodoHitRow>().First();
        IReadOnlyList<ActionDescriptor> menu = card.ActionsFor(row);
        Assert.Equal(["Open", "Make a Task", "Copy", "Show in Explorer"], menu.Select(a => a.Label));
        string before = File.ReadAllText(Path.Combine(_folder.Path, row.File));
        await ((AsyncRelayCommand)menu[1].Command!).ExecuteAsync(null);
        CanvasItemViewModel task = _h.Board.Items.Single(i => i.ItemType == CanvasItemType.Text);
        Assert.True(task.Model.IsTask);
        Assert.Equal("TODO one", task.Title);
        Assert.Contains("src/a.cs:1", (await _h.Items.GetByIdAsync(task.Id))!.TextContent, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_folder.Path, row.File)));
        Assert.True(await _h.Board.UndoAsync());
        Assert.DoesNotContain(_h.Board.Items, i => i.ItemType == CanvasItemType.Text);
    }

    [Fact]
    public async Task Stop_AndLeavingThePad_EndTheSearch()
    {
        Fill();
        var git = new WaitingGit();
        TodoFinderElementViewModel card = await AddAsync(_folder.Path);
        card.Scanner = new TodoScanner(git);
        card.FindCommand.Execute(null);
        await git.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(card.IsReading && card.IsFirstReading);
        card.StopCommand.Execute(null);
        Assert.False(card.IsReading);
        await git.Ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await card.Following.WaitAsync(TimeSpan.FromSeconds(10));

        card.Scanner = new TodoScanner(git = new WaitingGit());
        card.FindCommand.Execute(null);
        await git.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await _h.Main.ShowPadAsync(_other.Id);
        Assert.DoesNotContain(card, _h.Board.Items);
        await git.Ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task OnlyItsOwnUser_SeesAndRunsIt()
    {
        Fill();
        TodoFinderElementViewModel card = await AddAsync(_folder.Path);
        string name = Path.GetFileName(_folder.Path);
        Assert.True(PrivateCards.Has(CanvasItemType.TodoFinder));
        Assert.Null(card.AiContextText);
        Assert.DoesNotContain(name, JsonSerializer.Serialize(SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null)), StringComparison.Ordinal);
        Assert.DoesNotContain(name, DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model), StringComparison.Ordinal);
        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.False(card.FindCommand.CanExecute(null) || card.IsWaiting);
        await card.UseFolderAsync(Path.GetTempPath());
        Assert.Equal(_folder.Path, card.Folder);
    }

    [Fact]
    public void TwentyThousandFiles_DoNotStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        await Task.Run(() =>
        {
            for (int folder = 0; folder < 200; folder++)
            {
                Directory.CreateDirectory(Path.Combine(_folder.Path, $"d{folder:000}"));
            }

            Parallel.For(0, 20_000, i => File.WriteAllText(Path.Combine(_folder.Path, $"d{i % 200:000}", $"f{i:00000}.cs"), $"class C{i}\n{{\n{(i % 3 == 0 ? $"    // TODO number {i}\n" : string.Empty)}}}\n"));
        });
        TodoFinderElementViewModel card = await AddAsync(_folder.Path);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        long start = Environment.TickCount64;
        TimeSpan reading = await UiPause.LongestAsync(() => FindAsync(card));
        long took = Environment.TickCount64 - start;
        TimeSpan filtering = await UiPause.LongestAsync(async () =>
        {
            foreach (string text in new[] { "1", "19", "199", string.Empty })
            {
                card.Filter = text;
                await HiddenDesktop.SettleAsync();
            }
        });
        TimeSpan again = await UiPause.LongestAsync(() => FindAsync(card));
        output.WriteLine($"20,000 files in {took} ms: longest pause {reading.TotalMilliseconds:F0} ms, filtering {filtering.TotalMilliseconds:F0} ms, again {again.TotalMilliseconds:F0} ms, {card.Status}");
        Assert.Equal("6,667 in 6,667 files", card.Status);
        Assert.True(SmallCard.In<ListBoxItem>(chrome).Count() < 60);
        Assert.All(new[] { reading, filtering, again }, p => Assert.True(p < UiPause.Allowed, $"{p.TotalMilliseconds} ms"));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        Fill();
        _folder.Write("src/Orders/OrderService.cs", "\n\n// TODO: retry when the payment service is down\n\n// HACK until the new prices are here\n");
        _folder.Write("docs/خطة.md", "TODO: إضافة صفحة التقارير");
        TodoFinderElementViewModel empty = await AddAsync(null);
        TodoFinderElementViewModel waiting = await AddAsync(_folder.Path);
        TodoFinderElementViewModel found = await AddAsync(_folder.Path);
        await FindAsync(found);
        TodoFinderElementViewModel reading = await AddAsync(_folder.Path);
        reading.Scanner = new TodoScanner(new WaitingGit());
        reading.FindCommand.Execute(null);
        TodoFinderElementViewModel arabic = await AddAsync(_folder.Path, "مهام الكود");
        await FindAsync(arabic);
        await SmallCard.DrawAsync("todo", theme, empty, waiting, reading, found, arabic);
        reading.StopCommand.Execute(null);
    });

    private void Fill()
    {
        _folder.Write("src/a.cs", "// TODO one\n\n// FIXME two");
        _folder.Write("web/b.js", "/* HACK three");
        _folder.Write("clean.txt", "todo");
    }

    private static async Task FindAsync(TodoFinderElementViewModel card)
    {
        card.FindCommand.Execute(null);
        await card.Following.WaitAsync(TimeSpan.FromSeconds(120));
    }

    private async Task<TodoFinderElementViewModel> AddAsync(string? folder, string title = "TODO Finder")
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.TodoFinder, title, CanvasRect.Create(0, 0, 340, 260), StorageMode.Inline, _h.Clock.UtcNow,
            new TodoFinderElementCore(new TodoFinderElementData { Folder = folder }).Save(), metadata: title[0] > 'z' ? "{\"direction\":\"rtl\"}" : null);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return (TodoFinderElementViewModel)_h.Board.Items.Single(i => i.Id == item.Id);
    }

    /// <summary>Answers only when it is cancelled.</summary>
    private sealed class WaitingGit : ISandboxedCommandRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                return SandboxRunResult.Refused("never");
            }
            finally
            {
                Ended.TrySetResult();
            }
        }
    }
}
