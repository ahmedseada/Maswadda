using System.Text;
using System.Text.Json;
using Maswadda.App.AppWindows;
using Maswadda.App.AppWindows.Export;
using Maswadda.App.Sharing;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.AppExport;
using Maswadda.Application.Calendar;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.AppExport;

/// <summary>Exports from a real database with small stand-ins for the program's files, and searches every byte of the result.</summary>
public sealed class AppExporterTests : IAsyncLifetime
{
    private const string Person = "Planted Person";
    private const string Token = "planted-token-4711";
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "PlantedFolder", "plan.txt");

    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaExport_").FullName;
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private string Place => Path.Combine(_root, "Place");

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync();
        _h.Clock.UtcNow = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(Place);
        _pad = await _h.CreatePadAsync("Trip of " + Environment.UserName);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task APad_TakesOnlyWhatMayGo_AndNothingPrivateIsInAnyByte()
    {
        IServiceProvider s = _h.Services;
        await s.GetRequiredService<IUiStateStore>().SaveAsync("sharing.name", new SharingHost.SharingName(Person));
        ISettingsService settings = s.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(settings.Current with { Theme = AppTheme.Dark, McpServerToken = Token + "-mcp" });
        PadVariables variables = s.GetRequiredService<PadVariables>();
        await variables.SaveAsync(new PadVariable { Name = "Hotel", BoardId = _pad.Id }, "Blue Star");
        await variables.SaveAsync(new PadVariable { Name = "Door", BoardId = _pad.Id, IsSecret = true }, Token + "-door");
        await variables.SaveAsync(new PadVariable { Name = "Unused", BoardId = _pad.Id }, "planted-unused");
        Board other = await _h.CreatePadAsync("planted-other-pad");
        await AddAsync(CanvasItemType.Text, "Elsewhere", "planted-other-card", other.Id);

        CanvasItem note = await AddAsync(CanvasItemType.Text, "Note for " + Person, $"Stay at {{{{Hotel}}}}, code {{{{Door}}}} which is {Token}-door. Ask {Environment.UserName} or see {Folder}\npassword: planted-password");
        CanvasItem portal = await AddAsync(CanvasItemType.BoardPortal, "planted-other-pad", other.Id.ToString("D"));
        CanvasItem mermaid = await AddAsync(CanvasItemType.Mermaid, "Way", """{"source":"graph TD; A-->B","viewMode":"Split"}""");
        CanvasItem timer = await AddAsync(CanvasItemType.Timer, "Tea", null);
        CanvasItem api = await AddAsync(CanvasItemType.ApiRequest, "Weather", ApiText());
        CanvasItem chat = await AddAsync(CanvasItemType.Chat, "Talk", JsonSerializer.Serialize(new ChatElementData { Turns = [new ChatTurnData { Id = Guid.NewGuid(), Question = "What is " + Folder, Answer = "A plan" }], ModelPath = Folder }, ElementJson.Options));
        CanvasItem repository = await AddAsync(CanvasItemType.Repository, "Code", new RepositoryElementCore(new RepositoryElementData { Address = "https://github.com/example/app" }).Save());
        CanvasItem project = await AddAsync(CanvasItemType.Project, "Sprint", new ProjectElementCore(new ProjectElementData { Address = "https://github.com/example/app", Column = "planted-column", Mine = true }).Save());
        CanvasItem calendar = await AddAsync(CanvasItemType.Calendar, "Plan", new CalendarElementCore(new CalendarElementData { ShowOutlook = true, Events = [new CalendarEvent { Title = "Fly", Place = "Gate 4", Note = "from " + Folder }] }).Save());
        CanvasItem picture = await AddFileAsync(CanvasItemType.Image, "Map", "map.png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
        await AddFileAsync(CanvasItemType.File, "Keys", "id_rsa", Encoding.ASCII.GetBytes("planted-key-file"));
        await AddFileAsync(CanvasItemType.File, "Data", "old.sqlite", Encoding.ASCII.GetBytes("planted-database"));
        foreach (CanvasItemType type in Enum.GetValues<CanvasItemType>().Where(t => !ExportRules.Goes(t) && t is not (CanvasItemType.Markdown or CanvasItemType.SectionHeader or CanvasItemType.Callout or CanvasItemType.EmbedBrowser)))
        {
            await AddAsync(type, "Stays " + type, $$"""{"value":"planted-private-{{type}}","path":{{JsonSerializer.Serialize(Folder)}}}""");
        }

        IConnectionRepository lines = s.GetRequiredService<IConnectionRepository>();
        await lines.SaveAsync(CanvasConnection.Create(_pad.Id, note.Id, picture.Id, _h.Clock.UtcNow, "made by " + Person));

        AppExporter exporter = Exporter();
        ExportPlan plan = await exporter.PlanAsync(AppTarget.Pad(_pad.Id));
        Assert.Null(plan.Problem);
        Assert.Equal(10, plan.Pad.Cards.Count);
        Assert.Equal(24, plan.Pad.LeftOut.Count); // 22 types and 2 files
        Assert.Contains(plan.Pad.LeftOut, n => n is { Card: "Keys", Why: "its file holds keys or passwords" });
        Assert.Equal(new[] { "Code", "planted-other-pad", "Sprint", "Talk", "Weather" }.Order(), plan.Pad.WithLess.Select(n => n.Card).Order());
        Assert.Equal("Door", Assert.Single(plan.Pad.SecretVariables));
        Assert.Equal(7, plan.FileBytes);
        Assert.True(plan.Pad.Gaps > 5);

        var steps = new List<double>();
        string made = (await exporter.ExportAsync(plan, new ExportChoice("My Trip", Place, IsComplete: true), new AppWindowSettings { Name = "x", StartupShortcut = Folder, Place = new AppWindowPlace(1, 2, 3, 4, false) }, new Steps(steps))).Folder;
        Assert.Equal(Path.Combine(Place, "My Trip"), made);
        Assert.Equal(1, steps[^1]);
        Assert.Equal(new[] { "Data", "My Trip.exe", "Program" }.Order(), Directory.EnumerateFileSystemEntries(made).Select(Path.GetFileName).Order());
        Assert.Equal([made], Directory.EnumerateFileSystemEntries(Place)); // no temporary folder
        Assert.Equal(new[] { "maswadda.db", "ui-state.json", "Vault" }.Order(), Directory.EnumerateFileSystemEntries(Path.Combine(made, "Data")).Select(Path.GetFileName).Order());

        AssertNowhere(made, "planted", Person, Environment.UserName, Environment.MachineName, _root, _h.Services.GetRequiredService<MaswaddaStorageOptions>().DataDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), other.Id.ToString("D"), _pad.Id.ToString("D"));

        // And what should be there is there, as the app reads it.
        ExportedApp app = ExportedApp.Read(Path.Combine(made, "Program"))!;
        Assert.Equal(AppTarget.Pad(plan.Pad.Board.Id).ToString(), app.Target);
        await using ServiceProvider there = new ServiceCollection().AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = app.DataDirectory }).BuildServiceProvider();
        await there.InitializeMaswaddaStorageAsync();
        Assert.Equal(AppTheme.Dark, there.GetRequiredService<ISettingsService>().Current.Theme);
        Board board = Assert.Single(await there.GetRequiredService<IBoardRepository>().GetAllAsync());
        Assert.Equal($"Trip of {ExportText.Gap}", board.Title);
        IReadOnlyList<CanvasItem> cards = await there.GetRequiredService<ICanvasItemRepository>().GetByBoardIdAsync(board.Id);
        CanvasItem Of(CanvasItem card) => cards.Single(c => c.Id == card.Id);
        Assert.Equal($"Stay at {{{{Hotel}}}}, code {{{{Door}}}} which is {ExportText.Gap}. Ask {ExportText.Gap} or see {ExportText.Gap}\npassword: {ExportText.Gap}", Of(note).TextContent);
        Assert.Equal("Note for " + ExportText.Gap, Of(note).Title);
        Assert.Equal(("Pad link", null), (Of(portal).Title, Of(portal).TextContent));
        Assert.Equal(MermaidViewMode.Split, MermaidElementCore.Load(Of(mermaid).TextContent).ViewMode);
        Assert.True(TimerElementCore.Load(Of(timer).TextContent, _h.Clock).Data.PlaySound);
        ApiRequestData request = ApiRequestElementCore.Load(Of(api).TextContent).Data;
        Assert.Equal("https://api.example.com/v1", request.Address);
        Assert.Equal(["Accept"], request.Headers.Select(h => h.Name));
        Assert.Equal((CanvasItemType.Text, true), (Of(chat).ItemType, Of(chat).TextContent!.Contains("A plan", StringComparison.Ordinal)));
        Assert.Equal("https://github.com/example/app", RepositoryElementCore.Load(Of(repository).TextContent).Data.Address);
        ProjectElementData sprint = ProjectElementCore.Load(Of(project).TextContent).Data;
        Assert.Equal(("https://github.com/example/app/milestones", null, false), (sprint.Address, sprint.Column, sprint.Mine));
        CalendarElementData plans = CalendarElementCore.Load(Of(calendar).TextContent).Data;
        Assert.Equal((false, "Gate 4"), (plans.ShowOutlook, Assert.Single(plans.Events).Place));
        IVaultStorageService vault = there.GetRequiredService<IVaultStorageService>();
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 1, 2, 3], await File.ReadAllBytesAsync(vault.ResolveAbsolutePath(Of(picture).FilePath!)));
        Assert.Equal("made by " + ExportText.Gap, Assert.Single(await there.GetRequiredService<IConnectionRepository>().GetByBoardIdAsync(board.Id)).Label);
        PadVariable variable = Assert.Single(await there.GetRequiredService<IVariableRepository>().LoadAllAsync());
        Assert.Equal(("Hotel", "Blue Star"), (variable.Name, variable.Stored));
        AppWindowSettings window = await new AppWindowSettingsStore(there.GetRequiredService<IUiStateStore>()).OfAsync(AppTarget.Pad(board.Id));
        Assert.Equal(("My Trip", null, null), (window.Name, window.StartupShortcut, window.Place));
    }

    [Fact]
    public async Task OneCard_GoesAlone_AndAPrivateOneDoesNot()
    {
        CanvasItem note = await AddAsync(CanvasItemType.Text, "Shopping", "tea");
        await AddAsync(CanvasItemType.Text, "Neighbour", "planted");
        CanvasItem secret = await AddAsync(CanvasItemType.Secret, "Safe", "planted");
        AppExporter exporter = Exporter();
        ExportPlan plan = await exporter.PlanAsync(AppTarget.Card(note.Id));
        Assert.Equal((1, "Shopping"), (plan.Pad.Cards.Count, plan.Pad.Board.Title)); // not the name of its pad
        string made = (await exporter.ExportAsync(plan, new ExportChoice("قائمة: التسوق", Place, false), new AppWindowSettings())).Folder;
        Assert.Equal("قائمة  التسوق", Path.GetFileName(made));
        Assert.False(Directory.Exists(Path.Combine(made, "Program", "dotnet")));
        AssertNowhere(made, "planted", "Neighbour", Environment.UserName);

        ExportPlan not = await exporter.PlanAsync(AppTarget.Card(secret.Id));
        Assert.Equal("This card cannot be exported: it holds a secret.", not.Problem);
        await Assert.ThrowsAsync<ExportException>(() => exporter.ExportAsync(not, new ExportChoice("Safe", Place, false), new AppWindowSettings()));
        await Assert.ThrowsAsync<ExportException>(() => exporter.PlanAsync(AppTarget.Card(Guid.NewGuid())));
        Assert.Equal([made], Directory.EnumerateFileSystemEntries(Place));
    }

    [Fact]
    public async Task NothingIsOverwritten_AndACancelOrAFailureLeavesNothing()
    {
        CanvasItem note = await AddAsync(CanvasItemType.Text, "Note", "tea");
        AppExporter exporter = Exporter();
        ExportPlan plan = await exporter.PlanAsync(AppTarget.Card(note.Id));
        string mine = Path.Combine(Place, "Mine");
        Directory.CreateDirectory(mine);
        await File.WriteAllTextAsync(Path.Combine(mine, "keep.txt"), "keep");
        ExportException taken = await Assert.ThrowsAsync<ExportException>(() => exporter.ExportAsync(plan, new ExportChoice("Mine", Place, false), new AppWindowSettings()));
        Assert.Contains("already", taken.Message, StringComparison.Ordinal);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(mine, "keep.txt")));

        string data = _h.Services.GetRequiredService<MaswaddaStorageOptions>().DataDirectory;
        foreach (ExportChoice bad in (ExportChoice[])[new("A", data, false), new("A", Path.Combine(_root, "nowhere"), false), new("A", "relative", false), new("  ", Place, false)])
        {
            await Assert.ThrowsAsync<ExportException>(() => exporter.ExportAsync(plan, bad, new AppWindowSettings()));
        }

        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exporter.ExportAsync(plan, new ExportChoice("A", Place, true), new AppWindowSettings(), new Steps([], p =>
        {
            if (p > 0.3)
            {
                cancel.Cancel();
            }
        }), cancel.Token));
        Assert.Equal([mine], Directory.EnumerateFileSystemEntries(Place));

        ProgramFiles gone = plan.Program with { Program = [.. plan.Program.Program, new ProgramFile(Path.Combine(_root, "gone.dll"), "gone.dll", 5)] };
        await Assert.ThrowsAsync<ExportException>(() => exporter.ExportAsync(plan with { Program = gone }, new ExportChoice("A", Place, false), new AppWindowSettings()));
        Assert.Equal([mine], Directory.EnumerateFileSystemEntries(Place));
        Assert.Equal(["keep.txt"], Directory.EnumerateFileSystemEntries(mine).Select(Path.GetFileName));
    }

    [Fact]
    public void ProgramFiles_AreThoseMicrosoftsListNames()
    {
        ProgramFiles files = ProgramFiles.OfThisProgram();
        Assert.Null(files.Problem);
        Assert.Null(files.DotNetProblem);
        Assert.True(files.NeedsDotNet);
        string[] names = [.. files.FilesFor(complete: true).Select(f => f.Target)];
        Assert.Contains("Maswadda.App.dll", names);
        Assert.Contains("Maswadda.App.runtimeconfig.json", names);
        Assert.Contains(names, n => n.StartsWith(@"Assets\Mermaid\", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("Idrak", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith(@"dotnet\host\fxr\", StringComparison.Ordinal) && n.EndsWith("hostfxr.dll", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => Path.GetExtension(n) is ".pdb" or ".xml" or ".lib" || n.Contains("Tests", StringComparison.Ordinal) || (n.EndsWith(".exe", StringComparison.Ordinal) && !n.StartsWith("dotnet", StringComparison.Ordinal) && n != @"DeployHost\Maswadda.DeployHost.exe"));
        Assert.DoesNotContain("Maswadda.AppStarter.exe", names); // it gets the app's name
        Assert.NotNull(ProgramFiles.Read(_root, _root, _root).Problem);
    }

    [Fact]
    public async Task ADamagedExport_IsStillOne()
    {
        Assert.Null(ExportedApp.Read(_root));
        string program = Directory.CreateDirectory(Path.Combine(_root, "Program")).FullName;
        await File.WriteAllTextAsync(Path.Combine(program, ExportedApp.FileName), "{ nonsense");
        ExportedApp app = ExportedApp.Read(program)!;
        Assert.Equal((null, Path.Combine(_root, "Data")), (app.Target, app.DataDirectory));
    }

    [Fact]
    public async Task ADeployCard_TakesItsPublishedFiles_AndAsksForAnAdministrator()
    {
        string data = _h.Services.GetRequiredService<MaswaddaStorageOptions>().DataDirectory;
        var files = new Deploy.PretendFiles(data);
        var project = new DeployProject { Name = "shop", Source = Folder, Target = new DeployTarget("Default Web Site", "/shop", 80, "", "shop") };
        CanvasItem card = await AddAsync(CanvasItemType.Deploy, "Server", null);
        DeployVersion version = await files.AddAsync(card.Id, project.Id, "production", async (folder, ct) =>
        {
            Directory.CreateDirectory(Path.Combine(folder, "wwwroot"));
            await System.IO.File.WriteAllTextAsync(Path.Combine(folder, "wwwroot", "index.html"), "page", ct);
            await System.IO.File.WriteAllTextAsync(Path.Combine(folder, "appsettings.json"), """{"Db":{"Password":"planted-password-9"}}""", ct);
            await System.IO.File.WriteAllTextAsync(Path.Combine(folder, "shop.dll"), "program", ct);
            await System.IO.File.WriteAllTextAsync(Path.Combine(folder, "shop.runtimeconfig.json"), "{}", ct);
        });

        // A card from before can hold older versions, with their files. They do not go along, and stay here.
        var older = new DeployVersion("20200101-000000-000", DateTimeOffset.UnixEpoch, "", 1, 1);
        Directory.CreateDirectory(files.FolderOf(card.Id, project.Id, older.Id));
        await System.IO.File.WriteAllTextAsync(Path.Combine(files.FolderOf(card.Id, project.Id, older.Id), "old.dll"), "an older program");
        var gone = new DeployVersion("20990101-000000-000", new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero), "", 1, 1);
        card.UpdateText(new DeployElementCore(new DeployElementData { Projects = [project with { Versions = [gone, version, older] }], CopyOf = new DeployCopy(Guid.NewGuid(), new Dictionary<Guid, Guid>()) }).Save(), _h.Clock.UtcNow);
        await _h.Items.SaveAsync(card);

        AppExporter exporter = ActivatorUtilities.CreateInstance<AppExporter>(_h.Services, _h.Workspace, (IDateTimeProvider)_h.Clock, (Func<ProgramFiles>)StandIns, (Func<string, string?>)(_ => null), (IDeployFiles)files);
        ExportPlan plan = await exporter.PlanAsync(AppTarget.Card(card.Id));
        Assert.True(plan.AsksForAdministrator);
        Assert.Equal((4, version.Bytes, version.Bytes), (plan.Deployed.Files, plan.Deployed.Bytes, plan.FileBytes));
        Assert.StartsWith("appsettings.json", Assert.Single(plan.Deployed.Secrets), StringComparison.Ordinal);
        Assert.DoesNotContain("planted-password-9", string.Join(' ', plan.Deployed.Secrets), StringComparison.Ordinal);

        string made = (await exporter.ExportAsync(plan, new ExportChoice("Server", Place, IsComplete: true), new AppWindowSettings { Name = "x" })).Folder;
        ExportedApp app = ExportedApp.Read(Path.Combine(made, "Program"))!;
        Assert.True(app.AsAdministrator);
        await using ServiceProvider there = new ServiceCollection().AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = app.DataDirectory }).BuildServiceProvider();
        await there.InitializeMaswaddaStorageAsync();
        CanvasItem exported = Assert.Single(await there.GetRequiredService<ICanvasItemRepository>().GetByBoardIdAsync(plan.Pad.Board.Id));
        Assert.True(Directory.Exists(files.FolderOf(card.Id, project.Id, older.Id)));
        Assert.DoesNotContain(Directory.EnumerateFiles(made, "*", SearchOption.AllDirectories), f => Path.GetFileName(f) == "old.dll");
        DeployElementData held = DeployElementCore.Load(exported.TextContent).Data;
        Assert.Equal((project.Id, "", project.Target, null), (held.Projects[0].Id, held.Projects[0].Source, held.Projects[0].Target, held.CopyOf));
        DeployVersion packed = Assert.Single(held.Projects[0].Versions);
        Assert.Equal(version with { Packed = packed.Packed }, packed);
        using PublishedFiles published = PublishedFiles.Open(packed.FilesIn(new Deploy.PretendFiles(app.DataDirectory).FolderOf(exported.Id, project.Id, version.Id)))!;
        Assert.Equal("page", published.ReadText(@"wwwroot\index.html"));
        Assert.DoesNotContain("PlantedFolder", exported.TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeployCard_TakesTheVariablesItsProjectsRead_AndSecretsOnlyWithTheTick(bool withSecrets)
    {
        const string secret = "planted-secret-of-a-variable", other = "planted-private-value";
        using var bench = new Deploy.VariableBench();
        Guid shop = bench.App("Shop", false, "SHOP_KEY", "SHOP_COLOR", "SHOP_TOKEN");
        bench.Windows.OfUser["SHOP_KEY"] = secret;
        bench.Windows.OfUser["SHOP_COLOR"] = "planted-blue";
        bench.Windows.OfUser["NOT_READ"] = other;
        var project = new DeployProject { Id = shop, Name = "Shop", Source = bench.Projects[0].Source };
        CanvasItem card = await AddAsync(CanvasItemType.Deploy, "Server", new DeployElementCore(new DeployElementData { Projects = [project] }).Save());
        var published = new Deploy.PretendFiles(_root);
        DeployVersion version = await published.AddAsync(card.Id, shop, "Release", (folder, _) =>
        {
            Deploy.ReadsFile.Copy(project.Source, folder);
            return Task.CompletedTask;
        });
        card.UpdateText(new DeployElementCore(new DeployElementData { Projects = [project with { Versions = [version] }] }).Save(), _h.Clock.UtcNow);
        await _h.Items.SaveAsync(card);
        AppExporter exporter = ActivatorUtilities.CreateInstance<AppExporter>(_h.Services, _h.Workspace, (IDateTimeProvider)_h.Clock, (Func<ProgramFiles>)StandIns, (Func<string, string?>)(_ => null), (IDeployFiles)published, bench.Setter);

        ExportPlan plan = await exporter.PlanAsync(AppTarget.Card(card.Id));
        Assert.Equal((["SHOP_COLOR"], ["SHOP_KEY"]), (plan.Variables.Names.ToArray(), plan.Variables.Secrets.ToArray()), new Names());

        string made = (await exporter.ExportAsync(plan, new ExportChoice("Server", Place, IsComplete: false, withSecrets), new AppWindowSettings { Name = "x" })).Folder;
        string[] files = [.. Directory.EnumerateFiles(made, "*", SearchOption.AllDirectories)];
        Assert.Equal(withSecrets ? 1 : 0, files.Count(f => Holds(f, secret)));
        Assert.Single(files, f => Holds(f, "planted-blue"));
        Assert.DoesNotContain(files, f => Holds(f, other));

        static bool Holds(string file, string text) =>
            System.IO.File.ReadAllBytes(file).AsSpan() is var bytes && (bytes.IndexOf(System.Text.Encoding.UTF8.GetBytes(text)) >= 0 || bytes.IndexOf(System.Text.Encoding.Unicode.GetBytes(text)) >= 0);
    }

    private sealed class Names : IEqualityComparer<(string[], string[])>
    {
        public bool Equals((string[], string[]) x, (string[], string[]) y) => x.Item1.SequenceEqual(y.Item1) && x.Item2.SequenceEqual(y.Item2);

        public int GetHashCode((string[], string[]) obj) => 0;
    }

    private AppExporter Exporter() => ActivatorUtilities.CreateInstance<AppExporter>(_h.Services, _h.Workspace, (IDateTimeProvider)_h.Clock, (Func<ProgramFiles>)StandIns, (Func<string, string?>)(_ => null));

    private ProgramFiles StandIns()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "Running")).FullName;
        return new ProgramFiles([File("Maswadda.AppStarter.exe"), File("Maswadda.App.dll"), File("ar\\A.resources.dll")], [File("dotnet\\hostfxr.dll")], NeedsDotNet: true);

        ProgramFile File(string name)
        {
            string path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllBytes(path, new byte[3000]);
            return new ProgramFile(path, name, 3000);
        }
    }

    private async Task<CanvasItem> AddAsync(CanvasItemType type, string title, string? text, Guid? pad = null, string? file = null, string? fileName = null)
    {
        CanvasItem item = CanvasItem.Rehydrate(Guid.NewGuid(), pad ?? _pad.Id, type, title, text, file is null ? StorageMode.Inline : StorageMode.VaultManaged, file, fileName, null, null, null,
            CanvasRect.Create(10, 10, 300, 200), 1, null, _h.Clock.UtcNow, _h.Clock.UtcNow);
        await _h.Items.SaveAsync(item);
        return item;
    }

    private async Task<CanvasItem> AddFileAsync(CanvasItemType type, string title, string name, byte[] content)
    {
        string stored = $"{_pad.Id:D}/{name}";
        string path = Path.Combine(_h.Services.GetRequiredService<MaswaddaStorageOptions>().VaultDirectory, stored);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content);
        return await AddAsync(type, title, null, null, stored, name);
    }

    private static string ApiText()
    {
        ApiRequestElementCore request = ApiRequestElementCore.Load(null);
        request.Set(request.Data with
        {
            Address = "https://api.example.com/v1",
            Query = [new ApiRow { Name = "city", Value = "Cairo" }, new ApiRow { Name = "api_key", Value = "planted-query-key" }],
            Headers = [new ApiRow { Name = "Accept", Value = "application/json" }, new ApiRow { Name = "Authorization", Value = "Bearer planted-header", Secret = true }],
            SignIn = ApiSignIn.Basic,
            User = "planted-user",
            KeepAnswer = true
        });
        return request.Save();
    }

    /// <summary>In UTF-8 and UTF-16, whatever the letters' case, in the names of files and folders and in what they hold.</summary>
    private static void AssertNowhere(string folder, params string[] words)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            string content = Path.GetRelativePath(folder, path) + "\n";
            if (File.Exists(path))
            {
                byte[] bytes = File.ReadAllBytes(path);
                content += Encoding.UTF8.GetString(bytes) + "\n" + Encoding.Unicode.GetString(bytes) + "\n" + Encoding.Unicode.GetString(bytes, Math.Min(1, bytes.Length), Math.Max(0, bytes.Length - 1));
            }

            foreach (string word in words.SelectMany(w => new[] { w, w.Replace("\\", "\\\\", StringComparison.Ordinal), w.Replace('\\', '/') }))
            {
                int at = content.IndexOf(word, StringComparison.OrdinalIgnoreCase);
                Assert.True(at < 0, at < 0 ? null : $"{word} is in {Path.GetFileName(path)}: …{content[Math.Max(0, at - 60)..Math.Min(content.Length, at + 80)]}…");
            }
        }
    }

    private sealed class Steps(List<double> seen, Action<double>? then = null) : IProgress<double>
    {
        public void Report(double value)
        {
            seen.Add(value);
            then?.Invoke(value);
        }
    }
}
