using Maswadda.App.AppWindows;
using Maswadda.App.AppWindows.Export;
using Maswadda.App.Elements;
using Maswadda.Application.Ai;
using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>An exported card, whose published files are one zip file for each project.</summary>
public sealed partial class DeployCardTests
{
    /// <summary>Publishing PC, export, server, deploy, and the same once more from the exported app.</summary>
    [Fact]
    public async Task ExportedAndDeployedOnTheServer_EveryFileIsAsItWasPublished()
    {
        string place = Directory.CreateTempSubdirectory("MaswaddaDeployExport_").FullName;
        using var server = new IisWorkbench();
        try
        {
            string published = server.Net("Shop");
            VersionZipTests.Fill(published);
            await File.WriteAllTextAsync(Path.Combine(published, "assets", "keys.json"), "{\"key\":\"-----BEGIN " + "PRIVATE KEY-----\"}"); // no key, only what one starts with
            _publisher.Writes = published;
            DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")) with { IisFolder = @"D:\Apps\shop" }, Project("pages"));
            await RunAsync(card.Rows[0].RepublishCommand);
            DeployVersion here = card.Rows[0].Project.Versions[0];

            (string first, DeployElementData exported, _) = await ExportAsync(card.Id, _folder, _files, "First");
            string stored = Path.Combine(first, "Deploy", card.Id.ToString("N"), card.Rows[0].Project.Id.ToString("N"));
            Assert.Equal([Path.Combine(stored, here.Id, "files.zip")], Directory.EnumerateFiles(stored, "*", SearchOption.AllDirectories));
            Assert.Equal(here with { Packed = exported.Projects[0].Versions[0].Packed }, exported.Projects[0].Versions[0]);
            Assert.All(exported.Projects, p => Assert.NotNull(p.Versions[0].Packed));

            // An export of the export is the same again, without unpacking.
            (string second, DeployElementData again, string text) = await ExportAsync(card.Id, first, new PretendFiles(first), "Second");
            Assert.Equal(exported.Projects.Select(p => p.Versions[0]), again.Projects.Select(p => p.Versions[0]));

            // On the server.
            Directory.Delete(_files.Root, recursive: true);
            Directory.Move(Path.Combine(second, "Deploy"), _files.Root);
            CanvasItem item = (await _h.Items.GetByIdAsync(card.Id))!;
            await RemoveCardsAsync();
            item.UpdateText(text, _h.Clock.UtcNow);
            await _h.Items.SaveAsync(item);
            _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
            card = Card(item.Id);
            await _runs.LookForFilesAsync(card.Id, again);
            Assert.All(again.Projects, p => Assert.False(_runs.IsGone(card.Id, p.Id, p.Versions[0].Id)));
            await RunAsync(card.ConnectCommand);
            Assert.All(card.Rows, r => Assert.Equal("", r.Project.Source));
            foreach (DeployRow row in card.Rows)
            {
                await RunAsync(row.DeployCommand);
                Assert.Equal((null, null), (row.Reason, card.Notice));
            }

            Assert.Equal(["shop", "pages"], _iis.Deployed.Select(d => d.Name));
            DeployRequest request = _iis.Deployed[0];
            Assert.Equal([@"D:\Apps\shop", null], _iis.Deployed.Select(d => d.Folder)); // the folder in IIS goes along
            Assert.Equal(Path.Combine(_files.FolderOf(card.Id, request.ProjectId, here.Id), "files.zip"), request.From);
            await server.DeployAsync(request with { Target = new DeployTarget("Default Web Site", "/shop", 0, "", "shop"), Folder = null });
            VersionZipTests.AssertSame(published, server.LiveFolder("Default Web Site", "/shop"));

            // Without its zip file it says so, as with a folder.
            File.Delete(request.From);
            await _runs.LookForFilesAsync(card.Id, again);
            Assert.True(_runs.IsGone(card.Id, request.ProjectId, here.Id));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(place, recursive: true);
        }

        async Task<(string Data, DeployElementData Card, string Text)> ExportAsync(Guid card, string data, PretendFiles files, string name)
        {
            // The second one reads the card as the exported app has it.
            IServiceProvider app = _h.Services;
            ServiceProvider? opened = data == _folder ? null : new ServiceCollection().AddLogging().AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = data }).BuildServiceProvider();
            await using (opened)
            {
                ICanvasItemRepository items = (opened ?? app).GetRequiredService<ICanvasItemRepository>();
                if (opened is not null)
                {
                    await opened.InitializeMaswaddaStorageAsync();
                    CanvasItem mine = (await _h.Items.GetByIdAsync(card))!;
                    mine.UpdateText((await items.GetByIdAsync(card))!.TextContent, _h.Clock.UtcNow);
                    await _h.Items.SaveAsync(mine);
                }

                AppExporter exporter = ActivatorUtilities.CreateInstance<AppExporter>(app, _h.Workspace, (IDateTimeProvider)_h.Clock, new MaswaddaStorageOptions { DataDirectory = data },
                    (Func<ProgramFiles>)(() => Program(place)), (Func<string, string?>)(_ => null), (IDeployFiles)files);
                ExportPlan plan = await exporter.PlanAsync(AppTarget.Card(card));
                Assert.Equal((2, opened is null), (plan.Deployed.Versions.Count, plan.Deployed.WillBePacked));
                Assert.DoesNotContain(plan.Deployed.Secrets, s => s.Contains("keys.json", StringComparison.Ordinal));
                var steps = new List<double>();
                MadeApp made = await exporter.ExportAsync(plan, new ExportChoice(name, place, IsComplete: false), new AppWindowSettings { Name = name }, new Direct(steps));
                Assert.Equal([@"assets\keys.json"], made.Secrets);
                Assert.Equal(1, steps[^1]);
                Assert.Equal(steps.Order(), steps);
                ExportedApp result = ExportedApp.Read(Path.Combine(made.Folder, "Program"))!;
                Assert.Equal(made.PackedBytes, new DirectoryInfo(Path.Combine(result.DataDirectory, "Deploy")).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));
                await using ServiceProvider there = new ServiceCollection().AddLogging().AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = result.DataDirectory }).BuildServiceProvider();
                await there.InitializeMaswaddaStorageAsync();
                CanvasItem exported = (await there.GetRequiredService<ICanvasItemRepository>().GetByIdAsync(card))!;
                return (result.DataDirectory, DeployElementCore.Load(exported.TextContent).Data, exported.TextContent!);
            }
        }
    }

    /// <summary>The dialog can be open for long, and the card goes on meanwhile.</summary>
    [Fact]
    public async Task AnExportThatCannotPack_SaysWhy_AndLeavesNothing()
    {
        string place = Directory.CreateTempSubdirectory("MaswaddaDeployExport_").FullName;
        try
        {
            DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")));
            await RunAsync(card.Rows[0].RepublishCommand);
            AppExporter exporter = ActivatorUtilities.CreateInstance<AppExporter>(_h.Services, _h.Workspace, (IDateTimeProvider)_h.Clock, new MaswaddaStorageOptions { DataDirectory = _folder },
                (Func<ProgramFiles>)(() => Program(place)), (Func<string, string?>)(_ => null), (IDeployFiles)_files);
            ExportPlan plan = await exporter.PlanAsync(AppTarget.Card(card.Id));
            var choice = new ExportChoice("Server", place, IsComplete: false);
            using var stop = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exporter.ExportAsync(plan, choice, new AppWindowSettings(), new Stopping(stop), stop.Token));

            await RunAsync(card.Rows[0].RepublishCommand);
            ExportException why = await Assert.ThrowsAsync<ExportException>(() => exporter.ExportAsync(plan, choice, new AppWindowSettings()));
            Assert.Equal("“shop” was published again or deleted meanwhile. Close this window, and export again.", why.Message);
            Assert.Equal(["Running"], Directory.EnumerateFileSystemEntries(place).Select(f => Path.GetFileName(f)));

            string folder = _files.FolderOf(card.Id, card.Rows[0].Project.Id, card.Rows[0].Project.Versions[0].Id);
            await File.WriteAllTextAsync(@"\\?\" + Path.Combine(folder, "bad."), "x");
            plan = await exporter.PlanAsync(AppTarget.Card(card.Id));
            why = await Assert.ThrowsAsync<ExportException>(() => exporter.ExportAsync(plan, choice, new AppWindowSettings()));
            Assert.Contains("“bad.”", why.Message, StringComparison.Ordinal);
            File.Delete(@"\\?\" + Path.Combine(folder, "bad."));
            plan = await exporter.PlanAsync(AppTarget.Card(card.Id));
            Assert.True(Directory.Exists((await exporter.ExportAsync(plan, choice, new AppWindowSettings())).Folder));
        }
        finally
        {
            Directory.Delete(place, recursive: true);
        }
    }

    [Fact]
    public async Task APackedVersion_IsCopied_PutIntoAFolder_Measured_AndCleared()
    {
        (DeployElementViewModel card, DeployVersion packed) = await AddPackedAsync();
        DeployRow row = card.Rows[0];

        // The publish folder gets the files themselves, and nothing stays beside the zip file.
        _published.Real = new PublishFolder(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_folder, "data") });
        Directory.CreateDirectory(Out);
        await _runs.ChangeAsync(card.Id, "Folder", core => core.Put(core.Find(row.Project.Id)! with { Folder = Path.Combine(Out, "shop") }));
        Assert.Null(await _runs.PutInFolderAsync(card.Id, row.Project.Id, packed.Id, new Direct<string>(), CancellationToken.None));
        Assert.Equal("page", await File.ReadAllTextAsync(Path.Combine(Out, "shop", "wwwroot", "index.html")));
        Assert.Equal([packed.Id], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(_files.FolderOf(card.Id, row.Project.Id, packed.Id))!).Select(f => Path.GetFileName(f)));

        // A copied card has its own zip file.
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.DuplicateSelectedCommand);
        DeployElementViewModel copy = _h.Board.Items.OfType<DeployElementViewModel>().Single(c => c.Id != card.Id);
        DeployProject copied = copy.Rows[0].Project;
        await Eventually.TrueAsync(() => File.Exists(_runs.FilesOf(copy.Id, copied.Id, copied.Versions[0])));
        Assert.Equal(packed, copied.Versions[0]);

        // What clearing says is what the disk gets back.
        await RunAsync(Choice(card.ClearChoices, "deploy.clear.card"));
        Assert.Contains(AiGuidance.FormatBytes(packed.StoredBytes), _dialogs.Asked[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void TheScan_FindsTheSameInAZipFile()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_folder, "scan")).FullName, zip = Path.Combine(_folder, "scan.zip");
        foreach (string name in new[] { "Maswadda.App", "Maswadda.Application", "Maswadda.Infrastructure" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, name + ".dll"), Path.Combine(folder, name + ".dll"));
        }

        File.WriteAllText(Path.Combine(folder, "Maswadda.App.runtimeconfig.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "Maswadda.App.deps.json"), """{"libraries":{"A/1":{"type":"project"}},"targets":{"t":{"A/1":{"runtime":{"Maswadda.Infrastructure.dll":{}}}}}}""");
        File.WriteAllText(Path.Combine(folder, "appsettings.json"), """{"Db":"%DB_SERVER%"}""");
        File.WriteAllText(Path.Combine(folder, "appsettings.Staging.json"), "{}");
        Directory.CreateDirectory(Path.Combine(folder, "inner"));
        File.WriteAllText(Path.Combine(folder, "inner", "appsettings.Wrong.json"), """{"Db":"%NOT_READ%"}""");
        VersionZip.Pack(folder, zip);
        AppVariables from = AppVariableScan.Read(DeployKind.AspNetCore, string.Empty, folder), packed = AppVariableScan.Read(DeployKind.AspNetCore, string.Empty, zip);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(from), System.Text.Json.JsonSerializer.Serialize(packed));
        Assert.True(packed.Needed.Count > 2);
        Assert.Contains(packed.Needed, n => n.Name == "DB_SERVER");
        Assert.Equal(["Production", "Staging"], packed.Environments);
    }

    private async Task<(DeployElementViewModel Card, DeployVersion Packed)> AddPackedAsync()
    {
        DeployProject project = Project("shop");
        DeployElementViewModel card = await AddAsync(project);
        string folder = _files.FolderOf(card.Id, project.Id, project.Versions[0].Id), making = folder + "-making";
        Directory.Move(folder, making);
        Directory.CreateDirectory(Path.Combine(making, "wwwroot"));
        await File.WriteAllTextAsync(Path.Combine(making, "wwwroot", "index.html"), "page");
        Directory.CreateDirectory(folder);
        PackResult made = VersionZip.Pack(making, Path.Combine(folder, VersionZip.FileName));
        Directory.Delete(making, recursive: true);
        DeployVersion packed = project.Versions[0] with { Bytes = made.Bytes, Files = made.Files, Packed = made.Packed };
        await _runs.ChangeAsync(card.Id, "Packed", core => core.Put(project with { Versions = [packed] }));
        return (card, packed);
    }

    private static ProgramFiles Program(string place)
    {
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(place, "Running")).FullName, "Maswadda.AppStarter.exe");
        File.WriteAllBytes(file, new byte[3000]);
        return new ProgramFiles([new ProgramFile(file, "Maswadda.AppStarter.exe", 3000)], [], NeedsDotNet: true);
    }

    private sealed class Direct(List<double> steps) : IProgress<double>
    {
        public void Report(double value) => steps.Add(value);
    }

    private sealed class Stopping(CancellationTokenSource stop) : IProgress<double>
    {
        public void Report(double value) => stop.Cancel();
    }

    private sealed class Direct<T> : IProgress<T>
    {
        public void Report(T value)
        {
        }
    }
}
