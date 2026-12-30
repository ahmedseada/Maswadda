using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.Automation;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Launcher;
using Maswadda.Tests.TestDoubles;
using Xunit;
using static Maswadda.Tests.Launcher.EnvironmentTestKit;

namespace Maswadda.Tests.Deploy;

/// <summary>Publish on the Environment card, with pretended package managers and a pretended Deploy card.</summary>
public sealed class EnvironmentPublishTests : IDisposable
{
    private readonly PublishTestFolder _folder = new();
    private readonly FakeCards _cards = new();
    private readonly FakeState _state = new();
    private readonly string _data;
    private readonly DeployFiles _files;

    public EnvironmentPublishTests()
    {
        _data = Path.Combine(_folder.Root, "data");
        _files = new DeployFiles(new MaswaddaStorageOptions { DataDirectory = _data }, new FakeDateTimeProvider(DateTimeOffset.UtcNow));
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task OnlyProjects_HaveAPublish_AndNoneWithoutDeployCards()
    {
        await using (EnvironmentTestKit kit = await OpenAsync(NewRuns()))
        {
            Assert.Equal([("Shop", true), ("Tool", false), ("Site", false), ("Program", false)], kit.Card.Rows.Select(r => (r.Name, r.CanPublish)));
            Assert.Contains(kit.Row("Shop").BuildMenu(), m => m.Id == "service.publish");
            Assert.DoesNotContain(kit.Row("Tool").BuildMenu(), m => m.Id == "service.publish");
            Assert.Contains(kit.Card.GetActions(kit.Harness.Board.CreateActionContext(), ActionPlacement.ContextMenu), a => a.Id == "environment.publish");
        }

        await using EnvironmentTestKit without = await OpenAsync(new PublishRuns(_folder.Publisher, _files, _state, new FakeDateTimeProvider(DateTimeOffset.UtcNow)), wait: false);
        await Task.Delay(300);
        Assert.False(without.Card.CanPublishAny);
    }

    [Fact]
    public async Task OneProject_AsksForItsEnvironment_RemembersIt_AndGoesToTheDeployCard()
    {
        PublishRuns runs = NewRuns();
        await using EnvironmentTestKit kit = await OpenAsync(runs);
        EnvironmentServiceRow row = kit.Row("Shop");
        await RunAsync(row.PublishCommand);
        EnvironmentPublish question = kit.Card.Publish!;
        Assert.Equal(("Publish Shop", "production"), (question.Title, question.First.Environment));
        question.First.Environment = "staging";
        await RunAsync(question.PublishCommand);
        Assert.Null(kit.Card.Publish);
        await runs.Find(row.App.Id)!.Ended;
        await WaitAsync(() => row.Hint == "Published (staging).");
        Assert.True(row.IsHintQuiet);
        (Guid card, DeployProject project, DeployVersion version) = Assert.Single(_cards.Added);
        Assert.Equal(("Shop", row.App.Path, "staging", DeployKind.Static), (project.Name, project.Source, version.Environment, project.Kind));
        Assert.Contains("--mode staging", await File.ReadAllTextAsync(Path.Combine(_files.FolderOf(card, project.Id, version.Id), "index.html")), StringComparison.Ordinal);

        // Its output is in the card's output view until the service starts again.
        row.OutputCommand.Execute(null);
        await WaitAsync(() => kit.Card.Output!.Lines.Any(l => l.Text.StartsWith("> npm run build", StringComparison.Ordinal)));
        kit.Card.CloseOutputCommand.Execute(null);

        await RunAsync(row.PublishCommand);
        Assert.Equal("staging", kit.Card.Publish!.First.Environment);
        await RunAsync(kit.Card.Publish.CancelCommand);
        Assert.Null(kit.Card.Publish);
        Assert.Single(_cards.Added);
    }

    [Fact]
    public async Task All_AskOnce_AndAFailureOrACancelLeavesNoVersion()
    {
        _folder.AddNode("Bad", "\"build\": \"x\"");
        _folder.Add("Bad/fail.txt");
        _folder.AddWeb("Many/A");
        _folder.AddWeb("Many/B");
        PublishRuns runs = NewRuns();
        await using EnvironmentTestKit kit = await OpenAsync(runs, "Bad", "Many");
        await WaitAsync(() => kit.Card.Rows.Count(r => r.CanPublish) == 3);
        await RunAsync(kit.Card.PublishAllCommand);
        EnvironmentPublish question = kit.Card.Publish!;
        Assert.Equal([("Shop", true, true), ("Bad", true, false), ("Many", false, false)], question.Choices.Select(c => (c.Name, c.IsChecked, c.HasEnvironments)));
        Assert.Contains("several projects", question.Choices[2].Problem, StringComparison.Ordinal);
        _folder.Add("Shop/hang.txt");
        await RunAsync(question.PublishCommand);
        Assert.Equal(1, _cards.Asked);

        EnvironmentServiceRow bad = kit.Row("Bad");
        await WaitAsync(() => bad.Hint == @"Not published. The build failed: src\main.ts:3:1 - error TS2304: Cannot find name 'x'.");
        Assert.False(bad.IsHintQuiet);
        EnvironmentServiceRow shop = kit.Row("Shop");
        Assert.Equal((true, "Publishing (production)…"), (shop.IsPublishing, shop.Hint));
        Assert.Contains(shop.BuildMenu(), m => m.Id == "service.cancelPublish");
        await WaitAsync(() => runs.Find(shop.App.Id)!.OpenOutput().ReadNew().Contains("hanging"));
        shop.CancelPublishCommand.Execute(null);
        await runs.Find(shop.App.Id)!.Ended;
        await WaitAsync(() => shop.Hint == "Publishing was cancelled.");
        Assert.Empty(_cards.Added);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_data, "Deploy")));

        // Choosing no card publishes nothing; a card that can't take it leaves no files behind.
        _cards.Card = null;
        File.Delete(Path.Combine(_folder.Root, "Bad", "fail.txt"));
        await RunAsync(bad.PublishCommand);
        Assert.Equal(string.Empty, bad.Hint);
        (_cards.Card, _cards.Fails) = (Guid.NewGuid(), true);
        await RunAsync(bad.PublishCommand);
        await WaitAsync(() => bad.Hint == "Not published. The card is gone.");
        Assert.Empty(Directory.GetDirectories(Path.Combine(_data, "Deploy"), "20*", SearchOption.AllDirectories));
    }

    [Fact]
    public void TheButton_ShowsOnTheKeyboard_AndPicturesAreDrawn() => HiddenDesktop.Run(async () =>
    {
        PublishRuns runs = NewRuns();
        _folder.AddNode("Admin", "\"build\": \"x\"");
        _folder.Add("Admin/fail.txt");
        await using EnvironmentTestKit kit = await OpenAsync(runs, "Admin");
        await WaitAsync(() => kit.Card.Rows.Count(r => r.CanPublish) == 2);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(kit.Card);
        try
        {
            Button publish = SmallCard.In<Button>(chrome).First(b => b.Name == "Publish");
            Assert.Equal((0d, true), (publish.Opacity, publish.IsVisible));
            Assert.Equal(1, SmallCard.In<Button>(chrome).Count(b => b.Name == "Publish" && b.IsVisible) - 1); // Shop and Admin only
            Keyboard.Focus(publish);
            await HiddenDesktop.SettleAsync();
            Assert.Equal(1d, publish.Opacity);
            CardPictures.Save(chrome, "publish-focus", 1.5);
        }
        finally
        {
            window.Close();
        }

        TimeSpan pause = await UiPause.LongestAsync(() => RunAsync(kit.Card.PublishAllCommand));
        Assert.True(pause < UiPause.Allowed, $"{pause.TotalMilliseconds} ms");
        Output($"Longest pause while looking: {pause.TotalMilliseconds:0} ms");
        await PicturesAsync("publish-all");
        await RunAsync(kit.Card.Publish!.CancelCommand);
        await RunAsync(kit.Row("Shop").PublishCommand);
        await PicturesAsync("publish-one");
        _folder.Add("Shop/hang.txt");
        await RunAsync(kit.Card.Publish!.PublishCommand);
        await RunAsync(kit.Row("Admin").PublishCommand);
        await WaitAsync(() => kit.Row("Admin").Hint.StartsWith("Not published", StringComparison.Ordinal));
        await PicturesAsync("publish-runs");
        kit.Card.ToggleDirectionCommand.Execute(null);
        await PicturesAsync("publish-runs-rtl");
        kit.Card.PublishAllCommand.Execute(null);
        await WaitAsync(() => kit.Card.HasPublish);
        await PicturesAsync("publish-all-rtl");
        kit.Row("Shop").CancelPublishCommand.Execute(null);
        await runs.Find(kit.Row("Shop").App.Id)!.Ended;

        async Task PicturesAsync(string name)
        {
            foreach (string theme in new[] { "Light", "Dark" })
            {
                await SmallCard.DrawAsync(name, theme, kit.Card);
            }
        }
    });

    private static void Output(string line)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_TEST_PICTURES") is { Length: > 0 } folder)
        {
            File.AppendAllText(Path.Combine(folder, "pauses.txt"), line + Environment.NewLine);
        }
    }

    private PublishRuns NewRuns() => new(_folder.Publisher, _files, _state, new FakeDateTimeProvider(DateTimeOffset.UtcNow), _cards);

    private async Task<EnvironmentTestKit> OpenAsync(PublishRuns runs, params string[] more) => await OpenAsync(runs, wait: true, more);

    private async Task<EnvironmentTestKit> OpenAsync(PublishRuns runs, bool wait, params string[] more)
    {
        string shop = _folder.AddNode("Shop", "\"build\": \"vite build\"");
        _folder.Add("Shop/.env.staging");
        EnvironmentTestKit kit = await CreateAsync(publishes: runs);
        await kit.Catalog.AddAppsAsync(
        [
            new LauncherApp { Name = "Shop", Path = shop, StartCommand = "npm run dev" },
            new LauncherApp { Name = "Tool", Path = Path.GetDirectoryName(_folder.Add("Tool/start.cmd"))!, StartCommand = "start.cmd" },
            new LauncherApp { Name = "Site", Path = "https://example.com" },
            new LauncherApp { Name = "Program", Path = _folder.Add("Shop/run.exe") }, // beside a project, but not one
            .. more.Select(n => new LauncherApp { Name = n, Path = Path.Combine(_folder.Root, n), StartCommand = "x" })
        ], null);
        await WaitAsync(() => kit.Card.Rows.Count == 4 + more.Length && (!wait || kit.Row("Shop").CanPublish));
        return kit;
    }

    private sealed class FakeCards : IDeployCards
    {
        private readonly ConcurrentDictionary<string, Guid> _projects = new();

        public Guid? Card { get; set; } = Guid.NewGuid();

        public bool Fails { get; set; }

        public int Asked { get; private set; }

        public ConcurrentQueue<(Guid Card, DeployProject Project, DeployVersion Version)> Added { get; } = [];

        public Task<Guid?> ChooseAsync(Guid boardId, Guid nearCardId, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(Card);
        }

        public Task<Guid> ProjectIdAsync(Guid boardId, Guid cardId, string source, CancellationToken ct) => Task.FromResult(_projects.GetOrAdd(source, _ => Guid.NewGuid()));

        public Task AddVersionAsync(Guid boardId, Guid cardId, DeployProject project, DeployVersion version, CancellationToken ct)
        {
            if (Fails)
            {
                throw new DeployException("The card is gone.");
            }

            Added.Enqueue((cardId, project, version));
            return Task.CompletedTask;
        }
    }
}
