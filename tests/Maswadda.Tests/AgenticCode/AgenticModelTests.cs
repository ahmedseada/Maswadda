using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Maswadda.Ai.Idrak.AgenticCode;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.Elements;
using Maswadda.Application.Validation;
using Maswadda.Domain.Entities;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;
using ValidationResult = Maswadda.Application.Validation.ValidationResult;
using static Maswadda.Tests.AgenticCode.AgenticKit;

namespace Maswadda.Tests.AgenticCode;

/// <summary>A model on this computer does the job of an Agentic Code card: Idrak's agent and tools are real, the model is pretended.</summary>
[Collection(PauseTests.Name)]
public sealed class AgenticModelTests(ITestOutputHelper output) : IAsyncLifetime
{
    private AgenticKit _kit = null!;

    private PretendModel Model => _kit.Models.Model1;

    public async Task InitializeAsync() => _kit = await CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    [Fact]
    public async Task TheAgentOfTheUser_IsTheDefault_AndEveryInstalledModelIsOffered_WithWhatItDidInTheTest()
    {
        AgenticCodeElementViewModel card = await AddAsync("Go");
        await card.ModelChoice.ListAsync(withFits: true);
        Assert.Null(card.ModelChoice.SelectedPath);
        Assert.Equal("Claude Code", card.WorkerName);
        Assert.Contains("goes to its service", card.WorkerNote, StringComparison.Ordinal);
        Assert.Equal(
            [
                "Claude Code",
                "Qwen3-1.7B · 1.7B · solved 0 of 6 test jobs",
                "qwen2.5-coder-7b-instruct-q4_k_m · 7.6B · solved 1 of 6 test jobs",
                "Qwen3-8B-Q4_K_M · 8.2B · solved 1 of 3 test jobs, and 2 of 6 without thinking",
                "Qwen3-235B-A22B · 235B · may not fit this machine now · not tested"
            ],
            card.ModelChoice.Options.Select(o => o.Label));

        Choose(card, PretendModels.Huge.Id);
        Assert.Contains("stays here", card.WorkerNote, StringComparison.Ordinal);
        Assert.True(card.CanRun);
        Assert.Empty(_kit.Models.Created);
    }

    [Fact]
    public void ATrial_IsForExactlyTheModelThatRan()
    {
        Assert.Equal(CodeModelTrials.NotTested, CodeModelTrials.Of("DeepSeek-R1-0528-Qwen3-8B-Q4_K_M"));
        Assert.Equal(CodeModelTrials.NotTested, CodeModelTrials.Of("Qwen3-8B-Q8_0"));
        Assert.Equal("solved 1 of 1 test job, without thinking", CodeModelTrials.Of("qwen3.5-35b-a3b-q4_k_m"));
    }

    [Fact]
    public async Task TheChoice_IsKeptWithTheCard_AndLoadingUndoAndCopies_StartNothing()
    {
        AgenticCodeElementViewModel card = await AddAsync("Go", PretendModels.Tested.Id);
        await WaitAsync(() => AgenticCodeElementCore.Load(_kit.Pads.Items.GetByIdAsync(card.Id).GetAwaiter().GetResult()!.TextContent).Data.ModelPath == PretendModels.Tested.Id);
        _kit.Board.SelectByIds([card.Id]);
        await RunCommandAsync(_kit.Board.DuplicateSelectedCommand);
        Board other = await _kit.Pads.CreatePadAsync("Other");
        await _kit.Pads.Main.ShowPadAsync(other.Id);
        await _kit.Pads.Main.ShowPadAsync(_kit.Pad.Id);
        var again = (AgenticCodeElementViewModel)_kit.Board.Items.Single(i => i.Id == card.Id);
        Assert.Equal("Qwen3-8B-Q4_K_M", again.WorkerName);
        Choose(again, null);
        Assert.Equal("Claude Code", again.WorkerName);
        await Task.Delay(200);
        Assert.Empty(_kit.Models.Created);
        Assert.Empty(_kit.Ptys.Started);
        Assert.Empty(_kit.Workspaces.Made);
    }

    [Fact]
    public async Task TheModel_WorksInTheCopyOnly_AndMaswaddaRunsTheTests()
    {
        AgenticCodeElementViewModel card = await AddAsync("Fix the second line", PretendModels.Tested.Id);
        _kit.Tests.Result = new ValidationResult { Status = ValidationStatus.Failed, Totals = new TestTotals(3, 2, 1, 0) };
        Model.Calls("list_files");
        Model.Calls("search", ("pattern", "two"));
        Model.Calls("read_file", ("path", "app.txt"));
        Model.Calls("edit_file", ("path", "app.txt"), ("old_text", "two"), ("new_text", "2"));
        Model.Calls("run_command", ("command", "dotnet test"));
        Model.Calls("run_command", ("command", "git status"));
        Model.Calls("read_file", ("path", "../../outside.txt"));
        Model.Calls("write_file", ("path", "C:/Windows/Temp/maswadda-agentic.txt"), ("content", "x"));
        Model.Calls("write_file", ("path", ".env"), ("content", "KEY=1"));
        Model.Says("I changed the second line.\n```\ncode\n```\nAll tests pass!");
        await RunAsync(card);

        Assert.True(card.IsReady, card.Notice);
        Assert.True(card.Files.Count == 1, $"{card.Status} | {string.Join(" | ", card.Steps.Select(s => s.Text))}");
        Assert.Equal(["app.txt"], card.Files.Select(f => f.Path));
        Assert.Equal("one\ntwo\nthree\n", _kit.Repo.Read("app.txt"));
        Assert.True(card.HasFailed); // what the model says about the tests does not count
        Assert.Equal(1, _kit.Tests.Calls);
        Assert.Empty(_kit.Ptys.Started);
        Assert.False(File.Exists("C:/Windows/Temp/maswadda-agentic.txt"));
        string[] steps = [.. card.Steps.Select(s => s.Text)];
        Assert.Contains("List the files", steps);
        Assert.Contains("Search two", steps);
        Assert.Contains("Read app.txt", steps);
        Assert.Contains("Change app.txt", steps);
        Assert.Contains("Not run: dotnet test", steps);
        Assert.Contains("Not run: git status", steps);
        Assert.Contains(steps, s => s.StartsWith("Read ../../outside.txt: it did not work.", StringComparison.Ordinal));
        Assert.Contains(steps, s => s.StartsWith("Write C:/Windows/Temp/maswadda-agentic.txt: it did not work.", StringComparison.Ordinal));
        Assert.Contains(steps, s => s.StartsWith("Write .env: it did not work.", StringComparison.Ordinal) && s.Contains("not written here", StringComparison.Ordinal));
        Assert.Contains("It says: I changed the second line.", steps);
        Assert.Contains("It says: All tests pass!", steps);
        Assert.DoesNotContain("It says: code", steps);
        Assert.All(Model.Requests, r => Assert.NotEmpty(r.Tools!));
        Assert.DoesNotContain(Model.Requests.SelectMany(r => r.Tools!), t => t.Name == "run_command"); // not offered; a call of it runs nothing

        await RunCommandAsync(card.ApplyCommand);
        await card.Following;
        Assert.Equal("one\n2\nthree\n", _kit.Repo.Read("app.txt"));
    }

    [Fact]
    public async Task Stop_EndsItAtOnce_WhileItLoadsAndWhileItWrites_AndTheNextRequestKnowsTheJob()
    {
        AgenticCodeElementViewModel card = await AddAsync("Go on for ever", PretendModels.Tested.Id);
        _kit.Models.Loading = new();
        Task work = RunCommandAsync(card.RunCommand);
        await WaitAsync(() => card.IsWorking && card.Status.StartsWith("Loading", StringComparison.Ordinal));
        Assert.False(card.CanFinish); // it says itself when it is done
        card.Message = "mind the tests";
        await RunCommandAsync(card.SendCommand);
        Assert.Contains("still loading", card.Notice, StringComparison.Ordinal);
        TimeSpan loading = await StopAsync(card, work);

        _kit.Models.Loading = null;
        await RunCommandAsync(card.DiscardCommand);
        await card.Following;
        Model.Calls("write_file", ("path", "half.txt"), ("content", "half"));
        Model.Replies.Enqueue(new PretendReply(string.Empty, []) { IsEndless = true });
        work = RunCommandAsync(card.RunCommand);
        await WaitAsync(() => card.Status.Contains("word", StringComparison.Ordinal));
        TimeSpan writing = await StopAsync(card, work);
        output.WriteLine($"stopped in {loading.TotalMilliseconds:F0} ms while loading, {writing.TotalMilliseconds:F0} ms while writing");
        Assert.True(loading < TimeSpan.FromSeconds(2) && writing < TimeSpan.FromSeconds(2));
        Assert.Contains("Stopped", card.Status, StringComparison.Ordinal);
        Assert.Equal(["half.txt"], card.Files.Select(f => f.Path));
        Assert.Equal(0, _kit.Tests.Calls);

        Model.Says("I am done.");
        card.Message = "Only the first part";
        await RunCommandAsync(card.SendCommand);
        await card.Following;
        string asked = Model.Requests[^1].Messages.First(m => m.Role == "user").Content;
        Assert.Contains("Go on for ever", asked, StringComparison.Ordinal);
        Assert.Contains("Only the first part", asked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANote_IsReadBeforeTheNextStep_AndAFollowUpGoesOnInTheSameConversation()
    {
        AgenticCodeElementViewModel card = await AddAsync("First job", PretendModels.Tested.Id);
        var go = new TaskCompletionSource();
        Model.Asked = count =>
        {
            if (count == 1)
            {
                go.Task.Wait(TimeSpan.FromSeconds(20));
            }
        };
        Model.Calls("read_file", ("path", "app.txt"));
        Model.Calls("edit_file", ("path", "app.txt"), ("old_text", "two"), ("new_text", "2"));
        Task work = RunCommandAsync(card.RunCommand);
        await WaitAsync(() => Model.Requests.Count == 1 && card.IsWorking);
        card.Message = "keep it short";
        await RunCommandAsync(card.SendCommand);
        go.SetResult();
        await work.WaitAsync(TimeSpan.FromSeconds(30));
        await card.Following;
        Assert.Contains(Model.Requests[1].Messages, m => m.Role == "user" && m.Content.Contains("keep it short", StringComparison.Ordinal));

        Model.Calls("edit_file", ("path", "app.txt"), ("old_text", "three"), ("new_text", "3"));
        card.Message = "Now the third";
        await RunCommandAsync(card.SendCommand);
        await card.Following;
        Assert.Contains(Model.Requests[^1].Messages, m => m.Content.Contains("First job", StringComparison.Ordinal));
        Assert.Contains(Model.Requests[^1].Messages, m => m.Content.Contains("Now the third", StringComparison.Ordinal));
        Assert.Equal("one\n2\n3\n", await File.ReadAllTextAsync(Path.Combine(_kit.Runs.Find(card.Id)!.CopyFolder!, "app.txt")));
        Assert.Equal(2, _kit.Tests.Calls);
        Assert.Single(_kit.Models.Created);
    }

    [Fact]
    public async Task AModelThatDoesNotFinish_IsSaidBesideItsChanges()
    {
        AgenticCodeElementViewModel card = await AddAsync("Fix the second line", PretendModels.Tested.Id);
        Model.Calls("read_file", ("path", "app.txt"));
        Model.Calls("edit_file", ("path", "app.txt"), ("old_text", "two"), ("new_text", "2"));
        for (int i = 0; i < 40; i++)
        {
            Model.Calls("run_command", ("command", i % 2 == 0 ? "dotnet build" : "dotnet test"));
        }

        await RunAsync(card);
        Assert.True(card.IsReady && card.ShowsFiles && !card.ShowsSteps); // the steps, where it stands too, are not on the screen now
        Assert.StartsWith("Qwen3-8B-Q4_K_M did not finish: the model kept repeating the same calls", card.Warnings, StringComparison.Ordinal);

        Model.Replies.Clear();
        Model.Says("Now it is done.");
        card.Message = "Go on";
        await RunCommandAsync(card.SendCommand);
        await card.Following;
        Assert.Empty(card.Warnings);
    }

    [Fact]
    public async Task ALongPieceOfCode_ShowsThatItGrows()
    {
        List<CodeStep> steps = [];
        List<string> said = [];
        using ICodeWorker worker = _kit.Models.Create("model", "Model");
        Model.Says("Here it is:\n```csharp\nint a;\nint b;\n```\nThat is all.");
        await worker.WorkAsync(_kit.Repo.RepoFolder, "Go", steps.Add, said.Add, CancellationToken.None);
        Assert.Contains("Model writes code… 2 lines", said);
        Assert.DoesNotContain(said, s => s.Contains("int a", StringComparison.Ordinal));
        Assert.Equal(["It says: Here it is:", "It says: That is all."], steps.Take(2).Select(s => s.Text));
    }

    [Fact]
    public async Task AModelThatEndsWithoutAWord_IsNotShownAsDone()
    {
        AgenticCodeElementViewModel card = await AddAsync("Fix the second line", PretendModels.Tested.Id);
        Model.Calls("read_file", ("path", "app.txt"));
        Model.Says(string.Empty);
        Model.Says(string.Empty); // Idrak reminds it once that nothing changed
        await RunAsync(card);
        Assert.Equal("Nothing changed", card.Status);
        Assert.Equal("Qwen3-8B-Q4_K_M stopped without an answer", card.Warnings);
    }

    [Fact]
    public async Task AModelThatCannotBeLoaded_IsSaid_AndTheCopyIsGone()
    {
        _kit.Models.LoadError = "There is not enough memory.";
        AgenticCodeElementViewModel card = await AddAsync("Go", PretendModels.Huge.Id);
        await RunAsync(card);
        Assert.Equal("There is not enough memory.", card.Notice);
        Assert.True(card.IsIdle);
        Assert.All(_kit.Workspaces.Made, made => Assert.False(Directory.Exists(made)));
    }

    [Fact]
    public async Task AGuest_CannotChooseOrStartAModel()
    {
        AgenticCodeElementViewModel card = await AddAsync("Go", PretendModels.Tested.Id);
        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_kit.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.False(card.CanChooseWorker);
        Assert.False(card.RunCommand.CanExecute(null));
        await RunCommandAsync(card.RunCommand);
        card.ModelChoice.Selected = card.ModelChoice.Options[0];
        Assert.Equal(PretendModels.Tested.Id, card.ModelChoice.SelectedPath);
        Assert.Empty(_kit.Models.Created);
    }

    [Fact]
    public void AFastStream_DoesNotStopTheWindow_AndLoadingShowsTheSkeleton() => HiddenDesktop.Run(async () =>
    {
        AgenticCodeElementViewModel card = await AddAsync("Go", PretendModels.Tested.Id);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        _kit.Models.Loading = new();
        Task work = Task.CompletedTask;
        TimeSpan loading = await UiPause.LongestAsync(async () =>
        {
            work = RunCommandAsync(card.RunCommand);
            await WaitAsync(() => SmallCard.In<Skeleton>(chrome).Any(s => s.IsVisible));
        });

        // 40 steps, and between them 60 long replies as fast as they can be read.
        for (int i = 0; i < 40; i++)
        {
            Model.Calls("write_file", ("path", $"f{i}.txt"), ("content", string.Concat(Enumerable.Repeat("line\n", 200))));
        }

        Model.Says(string.Concat(Enumerable.Range(0, 20_000).Select(i => $"This is line {i} of a long answer.\n")));
        TimeSpan stream = await UiPause.LongestAsync(async () =>
        {
            _kit.Models.Loading.SetResult();
            await work.WaitAsync(TimeSpan.FromSeconds(60));
            await card.Following;
            await HiddenDesktop.SettleAsync();
        });
        output.WriteLine($"longest pause: loading {loading.TotalMilliseconds:F0} ms, stream {stream.TotalMilliseconds:F0} ms");
        Assert.DoesNotContain(SmallCard.In<Skeleton>(chrome), s => s.IsVisible);
        Assert.Equal(40, card.Files.Count);
        Assert.All(new[] { loading, stream }, p => Assert.True(p < UiPause.Allowed, $"{p.TotalMilliseconds} ms"));
        await _kit.EndJobsAsync();
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        AgenticCodeElementViewModel choosing = await AddAsync("Fix the second line and add a test for it", PretendModels.Tested.Id);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(choosing, theme);
        ComboBox list = SmallCard.In<ComboBox>(chrome).Single(c => c.IsVisible);
        Dress(chrome, window.Resources);
        list.IsDropDownOpen = true;
        await WaitAsync(() => choosing.ModelChoice.Options[^1].Label.Contains("may not fit", StringComparison.Ordinal));
        await HiddenDesktop.SettleAsync();
        await Task.Delay(300);
        var popup = (Popup)list.Template.FindName("PART_Popup", list) ?? SmallCard.In<Popup>(list).First();
        var drop = (FrameworkElement)popup.Child;
        Assert.Equal(5, SmallCard.In<ComboBoxItem>(drop).Count());

        // It stays inside the card, whatever stands in it.
        Point start = list.TranslatePoint(default, chrome);
        Assert.True(start.X + drop.ActualWidth <= chrome.ActualWidth, $"{start.X} + {drop.ActualWidth} in {chrome.ActualWidth}");
        Assert.True(start.Y + list.ActualHeight + drop.ActualHeight <= chrome.ActualHeight, $"{start.Y} + {drop.ActualHeight} in {chrome.ActualHeight}");

        // The list is a window of its own, so it is drawn on the picture of the card where it opens.
        Point at = list.TranslatePoint(new Point(0, list.ActualHeight), chrome);
        var both = new DrawingVisual();
        using (DrawingContext draw = both.RenderOpen())
        {
            draw.DrawRectangle((Brush)window.Resources["CanvasBackgroundBrush"], null, new Rect(0, 0, 800, 460));
            draw.DrawRectangle(new VisualBrush(chrome) { Stretch = Stretch.None }, null, new Rect(20, 20, chrome.ActualWidth, chrome.ActualHeight));
            draw.DrawRectangle(new VisualBrush(drop) { Stretch = Stretch.None }, null, new Rect(20 + at.X, 20 + at.Y, drop.ActualWidth, drop.ActualHeight));
        }

        Save(both, $"model-list-{theme}");
        list.IsDropDownOpen = false;
        window.Close();

        AgenticCodeElementViewModel loading = await AddAsync("Fix the second line", PretendModels.Tested.Id, "Fix the parser");
        AgenticCodeElementViewModel arabic = await AddAsync("أصلح الخطأ في السطر الثاني", PretendModels.Coder.Id, "مهمة برمجة", "{\"direction\":\"rtl\"}");
        AgenticCodeElementViewModel ready = await AddAsync("Fix the second line", PretendModels.Tested.Id, "Fix the list");
        Model.Calls("read_file", ("path", "app.txt"));
        Model.Calls("edit_file", ("path", "app.txt"), ("old_text", "two"), ("new_text", "2"));
        await RunAsync(ready);
        AgenticCodeElementViewModel working = await AddAsync("Fix the second line", PretendModels.Tested.Id, "Fix the tests");
        Model.Calls("list_files");
        Model.Calls("search", ("pattern", "two"));
        Model.Calls("read_file", ("path", "app.txt"));
        Model.Calls("edit_file", ("path", "app.txt"), ("old_text", "two"), ("new_text", "2"));
        Model.Replies.Enqueue(new PretendReply(string.Empty, []) { IsEndless = true });
        Task work = RunCommandAsync(working.RunCommand);
        await WaitAsync(() => working.Status.Contains("word", StringComparison.Ordinal));
        _kit.Models.Loading = new();
        Task load = RunCommandAsync(loading.RunCommand);
        await WaitAsync(() => loading.Status.StartsWith("Loading", StringComparison.Ordinal));
        await Task.Delay(400); // the skeleton comes after a moment
        Border stage = await SmallCard.DrawAsync("model", theme, arabic, loading, working, ready);
        Dress(stage, stage.Resources);
        await HiddenDesktop.SettleAsync();
        await Task.Delay(300);
        CardPictures.Save(stage, $"model-{theme}", scale: 1.5);
        await RunCommandAsync(working.StopCommand);
        await RunCommandAsync(loading.StopCommand);
        await Task.WhenAll(work, load);
        await _kit.EndJobsAsync();
    });

    /// <summary>The app's look of the choice: its style is found through the Application, which a test has not.</summary>
    internal static void Dress(DependencyObject root, ResourceDictionary resources)
    {
        foreach (ComboBox list in SmallCard.In<ComboBox>(root).ToList())
        {
            var style = new Style(typeof(ComboBox), (Style)resources[typeof(ComboBox)]);
            foreach (SetterBase setter in list.Style.Setters)
            {
                style.Setters.Add(setter);
            }

            foreach (TriggerBase trigger in list.Style.Triggers)
            {
                style.Triggers.Add(trigger);
            }

            list.Style = style;
            list.UpdateLayout();
        }
    }

    private static void Save(Visual picture, string name)
    {
        var host = new Border { Width = 800, Height = 460, Background = new VisualBrush(picture) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 800, 460) } };
        host.Measure(new Size(800, 460));
        host.Arrange(new Rect(0, 0, 800, 460));
        CardPictures.Save(host, name, scale: 1.5);
    }

    private async Task<AgenticCodeElementViewModel> AddAsync(string job, string? model = null, string title = "Agentic Code", string? metadata = null)
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync(job, title, metadata);
        await WaitAsync(() => card.ModelChoice.Options.Count == 5);
        if (model is not null)
        {
            Choose(card, model);
        }

        return card;
    }

    private static void Choose(AgenticCodeElementViewModel card, string? model) => card.ModelChoice.Selected = card.ModelChoice.Options.Single(o => o.Path == model);

    private static async Task RunAsync(AgenticCodeElementViewModel card)
    {
        await RunCommandAsync(card.RunCommand).WaitAsync(TimeSpan.FromSeconds(60));
        await card.Following.WaitAsync(TimeSpan.FromSeconds(60));
    }

    private static async Task<TimeSpan> StopAsync(AgenticCodeElementViewModel card, Task work)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await RunCommandAsync(card.StopCommand);
        await work.WaitAsync(TimeSpan.FromSeconds(20));
        TimeSpan took = clock.Elapsed;
        await card.Following;
        return took;
    }
}
