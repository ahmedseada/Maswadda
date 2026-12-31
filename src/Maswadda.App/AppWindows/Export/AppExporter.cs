using System.IO;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Sharing;
using Maswadda.Application.AppExport;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.TestServers;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.AppWindows.Export;

/// <summary>The newest published files of one project. They go as one zip file, so that nobody copies thousands of small ones.</summary>
/// <param name="Folder">Where the version is here.</param>
/// <param name="Target">The place of that folder in the data folder.</param>
public sealed record DeployedVersion(Guid Card, Guid Project, string Name, bool IsApp, DeployVersion Version, string Folder, string Target);

/// <summary>The published files of the exported Deploy cards.</summary>
/// <param name="Secrets">The names of settings that look like passwords or keys, never a value. Only of the files that are in no folder: the rest is looked at while it is packed.</param>
public sealed record DeployedFiles(IReadOnlyList<DeployedVersion> Versions, IReadOnlyList<string> Secrets)
{
    public static DeployedFiles None { get; } = new([], []);

    public int Files => Versions.Sum(v => v.Version.Files);

    /// <summary>Before packing.</summary>
    public long Bytes => Versions.Sum(v => v.Version.Bytes);

    /// <summary>What they take at most in the export; nobody knows it better before they are packed.</summary>
    public long MostBytes => Versions.Sum(v => v.Version.StoredBytes);

    public bool WillBePacked => Versions.Any(v => v.Version.Packed is null);
}

/// <summary>An export that is done.</summary>
/// <param name="Bytes">Of the whole folder, as good as it is known.</param>
/// <param name="PackedBytes">Of the published files in it.</param>
/// <param name="Secrets">What <see cref="DeployedFiles.Secrets"/> did not name yet.</param>
public sealed record MadeApp(string Folder, long Bytes, long PackedBytes, IReadOnlyList<string> Secrets);

/// <summary>The environment variables of the exported Deploy cards. On the other PC they are only suggestions until somebody sets them.</summary>
/// <param name="Cards">What each card takes along; with true the values of secrets go in clear.</param>
/// <param name="Names">Those that go with a value.</param>
/// <param name="Secrets">The names of those that have a secret value here, never the value.</param>
public sealed record ExportedVariables(IReadOnlyList<(Guid Card, Func<bool, DeployVariables> Of)> Cards, IReadOnlyList<string> Names, IReadOnlyList<string> Secrets)
{
    public static ExportedVariables None { get; } = new([], [], []);
}

/// <summary>What an export would hold; the dialog shows it before anything is written.</summary>
public sealed record ExportPlan(AppTarget Target, ExportedPad Pad, ProgramFiles Program)
{
    public DeployedFiles Deployed { get; init; } = DeployedFiles.None;

    public ExportedVariables Variables { get; init; } = ExportedVariables.None;

    /// <summary>Windows asks for an administrator when the exported app starts, because a Deploy card manages IIS.</summary>
    public bool AsksForAdministrator => Pad.Cards.Any(c => c.ItemType == CanvasItemType.Deploy);

    public long FileBytes => Pad.Files.Sum(f => f.Bytes) + Deployed.MostBytes;

    public long BytesFor(bool complete) => (complete ? Program.CompleteBytes : Program.ProgramBytes) + FileBytes;

    /// <summary>Why nothing can be exported.</summary>
    public string? Problem => Program.Problem
        ?? (Pad.Cards.Count > 0 || Target.Kind == AppTargetKind.Pad ? null
            : Pad.LeftOut is [{ } only, ..] ? $"This card cannot be exported: {only.Why}." : "That card is not there any more.");
}

/// <summary>What the user chose.</summary>
/// <param name="Folder">The exported app gets a folder of its own in it.</param>
/// <param name="WithSecretValues">The values of secret environment variables go along in clear.</param>
public sealed record ExportChoice(string Name, string Folder, bool IsComplete, bool WithSecretValues = false);

/// <summary>An export that cannot be done, said so that the user can do something about it.</summary>
public sealed class ExportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Makes a program of its own out of a card or pad: a copy of the running program's files, a new database that holds only
/// <see cref="ExportedPad"/>, and copies of its files. The user's own database, settings and folders are only read, and only
/// through the app's services. Everything here runs in the background.
/// </summary>
public sealed class AppExporter(
    BoardWorkspaceService workspace, ICanvasItemRepository items, IVariableRepository variables, PadVariables padVariables, IVaultStorageService vault,
    ISettingsService settings, IUiStateStore state, MaswaddaStorageOptions storage, IDateTimeProvider clock, Func<ProgramFiles>? program = null, Func<string, string?>? background = null,
    IDeployFiles? deployed = null, VariableSetter? deployVariables = null)
{
    private const int Buffer = 1024 * 1024;

    /// <summary>Reads what the card or pad holds now. Nothing is written.</summary>
    /// <exception cref="ExportException">It is gone.</exception>
    public Task<ExportPlan> PlanAsync(AppTarget target, CancellationToken ct = default) => Task.Run(async () =>
    {
        Guid? padId = target.Kind == AppTargetKind.Pad ? target.Id : (await items.GetByIdAsync(target.Id, ct).ConfigureAwait(false))?.BoardId;
        if (padId is not { } id || await workspace.LoadBoardAsync(id, ct).ConfigureAwait(false) is not { } pad)
        {
            throw new ExportException(target.Kind == AppTargetKind.Card ? "That card is not there any more." : "That pad is not there any more.");
        }

        ExportText text = await TextAsync(pad, ct).ConfigureAwait(false);
        ExportedPad content = ExportedPad.Of(
            pad, target.Kind == AppTargetKind.Card ? target.Id : null, text, name => padVariables.Find(name, id), FindFile, background ?? BackgroundImageStore.Default.ResolvePath, clock.UtcNow, ct);
        return new ExportPlan(target, content, (program ?? ProgramFiles.OfThisProgram)()) { Deployed = await DeployedOfAsync(content.Cards, ct).ConfigureAwait(false), Variables = await VariablesOfAsync(content.Cards, ct).ConfigureAwait(false) };
    }, ct);

    private async Task<ExportedVariables> VariablesOfAsync(IReadOnlyList<CanvasItem> cards, CancellationToken ct)
    {
        List<(Guid, Func<bool, DeployVariables>)> all = [];
        SortedSet<string> names = new(StringComparer.OrdinalIgnoreCase), secrets = new(StringComparer.OrdinalIgnoreCase);
        foreach (CanvasItem card in cards.Where(c => deployVariables is not null && c.ItemType == CanvasItemType.Deploy))
        {
            // The exported card has lost its source folders already, and they say best what an app reads.
            DeployElementCore core = DeployElementCore.Load((await items.GetByIdAsync(card.Id, ct).ConfigureAwait(false))?.TextContent);
            VariableProject[] projects = [.. core.Data.Projects.Select(p => new VariableProject(p.Id, p.Name, p.Kind, p.Source, PublishedOf(p), p.Environment, IsDeployed: false))];
            Func<bool, DeployVariables> of = await deployVariables!.ForExportAsync(card.Id, id => DeployVariables.KeyOf(core.Find(id)!.List), projects, ct).ConfigureAwait(false);
            all.Add((card.Id, of));
            foreach (SuggestedVariable variable in of(false).Suggested)
            {
                _ = variable.HadSecret ? secrets.Add(variable.Name) : variable.Value is not null && names.Add(variable.Name);
            }

            string? PublishedOf(DeployProject project)
            {
                try
                {
                    return project.Versions.Select(v => deployed is null ? null : v.FilesIn(deployed.FolderOf(card.Id, project.Id, v.Id))).FirstOrDefault(Path.Exists);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }

        return new ExportedVariables(all, [.. names], [.. secrets]);
    }

    /// <summary>The newest published files of each project of the Deploy cards. The exported card has no other version, also when this one still has.</summary>
    private async Task<DeployedFiles> DeployedOfAsync(IReadOnlyList<CanvasItem> cards, CancellationToken ct)
    {
        List<DeployedVersion> all = [];
        HashSet<string> secrets = new(StringComparer.OrdinalIgnoreCase);
        string data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storage.DataDirectory)) + Path.DirectorySeparatorChar;
        foreach (CanvasItem card in cards.Where(c => c.ItemType == CanvasItemType.Deploy))
        {
            // Its text was cleaned of everything that looks like a key, and the hash of packed files does.
            DeployElementCore core = DeployElementCore.Load(card.TextContent), here = DeployElementCore.Load((await items.GetByIdAsync(card.Id, ct).ConfigureAwait(false))?.TextContent);
            foreach (DeployProject project in core.Data.Projects.ToList())
            {
                ct.ThrowIfCancellationRequested();
                (DeployVersion Version, string Folder)? newest = (here.Find(project.Id)?.Versions ?? []).OrderByDescending(v => v.PublishedAt).Select(v => (v, FolderOf(card.Id, project.Id, v.Id)))
                    .Where(v => v.Item2 is { } there && Path.GetFullPath(there).StartsWith(data, StringComparison.OrdinalIgnoreCase) && Path.Exists(v.v.FilesIn(there))).Select(v => ((DeployVersion, string)?)(v.v, v.Item2!)).FirstOrDefault();
                core.Put(project with { Versions = newest is { } kept ? [kept.Version] : [] });
                if (newest?.Folder is not { } folder)
                {
                    continue;
                }

                var version = new DeployedVersion(card.Id, project.Id, project.Name, project.Kind == DeployKind.AspNetCore, newest.Value.Version, folder, Path.GetFullPath(folder)[data.Length..]);
                all.Add(version);
                try
                {
                    using PublishedFiles? files = PublishedFiles.Open(version.Version.FilesIn(folder));
                    foreach (string file in files?.Top ?? [])
                    {
                        ct.ThrowIfCancellationRequested();
                        secrets.UnionWith(PublishedSite.SecretsIn(file, files!.LengthOf(file)!.Value, version.IsApp, () => files.ReadText(file)));
                    }
                }
                catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException)
                {
                    // The export says what is wrong with them.
                }
            }

            card.UpdateText(core.Save(), clock.UtcNow);
        }

        return new DeployedFiles(all, [.. secrets]);

        string? FolderOf(Guid card, Guid project, string version)
        {
            try
            {
                return deployed?.FolderOf(card, project, version);
            }
            catch (ArgumentException)
            {
                return null; // no id of a version
            }
        }
    }

    /// <summary>Writes the exported app. After a failure or a cancel nothing of it is left.</summary>
    /// <param name="progress">From 0 to 1.</param>
    /// <exception cref="ExportException">Something the user can change.</exception>
    public Task<MadeApp> ExportAsync(ExportPlan plan, ExportChoice choice, AppWindowSettings window, IProgress<double>? progress = null, CancellationToken ct = default) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(choice);
        if (plan.Problem is { } problem || (choice.IsComplete && (problem = plan.Program.DotNetProblem) is not null))
        {
            throw new ExportException(problem);
        }

        string result = PlaceOf(choice);
        long total = plan.BytesFor(choice.IsComplete);
        CheckSpace(result, total);

        // Beside its place, so that the last step is only a new name; and new, so that everything in it is ours.
        string making = Path.Combine(choice.Folder, $".maswadda-export-{Guid.NewGuid():N}");
        try
        {
            string programFolder = Path.Combine(making, ExportedApp.ProgramFolder);
            string data = Path.Combine(making, ExportedApp.DataFolder);
            Directory.CreateDirectory(programFolder);
            var copy = new Copying(total, progress);
            await copy.FileAsync(plan.Program.StarterSource, Path.Combine(making, Path.GetFileName(result) + ".exe"), ct).ConfigureAwait(false);
            foreach (ProgramFile file in plan.Program.FilesFor(choice.IsComplete))
            {
                await copy.FileAsync(file.Source, Path.Combine(programFolder, file.Target), ct).ConfigureAwait(false);
            }

            var options = new MaswaddaStorageOptions { DataDirectory = data };
            foreach (ExportFile file in plan.Pad.Files)
            {
                await copy.FileAsync(file.Source, Path.Combine(options.VaultDirectory, file.Target), ct).ConfigureAwait(false);
            }

            long packedBytes = 0;
            HashSet<string> secrets = new(StringComparer.OrdinalIgnoreCase);
            DeployedVersion[] versions = [.. plan.Deployed.Versions];
            var zips = new DeployVersion[versions.Length];

            // Packing is work for one processor, and each version has a file of its own.
            await Parallel.ForAsync(0, versions.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8), CancellationToken = ct },
                async (i, stop) => zips[i] = await PackAsync(versions[i], Path.Combine(data, versions[i].Target), copy, secrets, stop).ConfigureAwait(false)).ConfigureAwait(false);
            foreach ((DeployedVersion version, DeployVersion packed) in versions.Zip(zips))
            {
                packedBytes += packed.StoredBytes;
                CanvasItem card = plan.Pad.Cards.First(c => c.Id == version.Card);
                DeployElementCore core = DeployElementCore.Load(card.TextContent);
                core.Put(core.Find(version.Project)! with { Versions = [packed] });
                card.UpdateText(core.Save(), clock.UtcNow);
            }

            foreach ((Guid card, Func<bool, DeployVariables> of) in plan.Variables.Cards)
            {
                string file = Path.Combine(data, VariableStore.PlaceOf(card));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, VariableStore.Write(of(choice.WithSecretValues)), ct).ConfigureAwait(false);
            }

            // A panel is shown as a pad with its cards.
            AppTarget target = plan.Target.Kind == AppTargetKind.Card && plan.Pad.Cards.Any(c => c.Id == plan.Target.Id && c.ItemType != CanvasItemType.Panel) ? plan.Target : AppTarget.Pad(plan.Pad.Board.Id);
            await WriteDataAsync(plan.Pad, options, ct).ConfigureAwait(false);
            await WriteWindowAsync(plan.Target, target, window with { Name = choice.Name.Trim() }, options, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(programFolder, ExportedApp.FileName), ExportedApp.FileFor(target.ToString(), plan.AsksForAdministrator), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await MoveAsync(making, result, ct).ConfigureAwait(false);
            progress?.Report(1);
            return new MadeApp(result, copy.Written + packedBytes, packedBytes, [.. secrets.Except(plan.Deployed.Secrets, StringComparer.OrdinalIgnoreCase)]);
        }
        catch (DeployException ex)
        {
            throw new ExportException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ExportException($"It could not be written: {ex.Message}", ex);
        }
        finally
        {
            await RemoveAsync(making).ConfigureAwait(false);
        }
    }, ct);

    /// <summary>Makes one file of a version, or copies it when it is one already. Its files are read once: for the zip file, its hash and the names of secrets.</summary>
    /// <returns>As it is in the export.</returns>
    private async Task<DeployVersion> PackAsync(DeployedVersion version, string folder, Copying copy, HashSet<string> secrets, CancellationToken ct)
    {
        using IDisposable? held = deployed?.Hold(version.Card, version.Project, version.Version.Id);
        string from = version.Version.FilesIn(version.Folder), to = Path.Combine(folder, VersionZip.FileName);
        if (!Path.Exists(from))
        {
            throw new ExportException($"“{version.Name}” was published again or deleted meanwhile. Close this window, and export again.");
        }

        Directory.CreateDirectory(folder);
        if (version.Version.Packed is not null)
        {
            await copy.FileAsync(from, to, ct, isPublished: true).ConfigureAwait(false);
            using VersionZip zip = VersionZip.Open(new FileStream(to, FileMode.Open, FileAccess.Read, FileShare.Read), version.Version);
            foreach (PackedEntry file in zip.Entries.Where(e => !e.IsFolder))
            {
                ct.ThrowIfCancellationRequested();
                Look(file.Path, file.Bytes, () => new StreamReader(zip.OpenFile(file.Path)!).ReadToEnd());
            }

            return version.Version;
        }

        PackResult made = VersionZip.Pack(version.Folder, to, (path, content) => Look(path, content.Length, () => new StreamReader(new MemoryStream(content.ToArray())).ReadToEnd()), copy.Add, ct);
        return made.Files == 0 ? throw new ExportException($"“{version.Name}” has no files. Publish it again, and then export.")
            : version.Version with { Bytes = made.Bytes, Files = made.Files, Packed = made.Packed };

        void Look(string path, long length, Func<string> read)
        {
            string[] found = [.. PublishedSite.SecretsIn(path, length, version.IsApp, read)];
            lock (secrets)
            {
                secrets.UnionWith(found);
            }
        }
    }

    /// <summary>The folder the app gets, when there is nothing with its name yet.</summary>
    public string PlaceOf(ExportChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (string.IsNullOrWhiteSpace(choice.Name))
        {
            throw new ExportException("Give it a name.");
        }

        if (!Path.IsPathFullyQualified(choice.Folder) || !Directory.Exists(choice.Folder))
        {
            throw new ExportException("Choose a folder that is there.");
        }

        string result = Path.Combine(Path.GetFullPath(choice.Folder), AppShortcuts.FileNameOf(choice.Name));
        if (IsIn(result, storage.DataDirectory) || IsIn(result, AppContext.BaseDirectory))
        {
            throw new ExportException("That folder belongs to Maswadda itself. Choose another one.");
        }

        return Directory.Exists(result) || File.Exists(result)
            ? throw new ExportException($"There is already something named “{Path.GetFileName(result)}” there. Choose another name.")
            : result;

        static bool IsIn(string path, string folder) =>
            (path + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void CheckSpace(string result, long bytes)
    {
        try
        {
            if (Path.GetPathRoot(result) is { Length: > 0 } root && !root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).AvailableFreeSpace < bytes + (20L * 1024 * 1024))
            {
                throw new ExportException("There is not enough space on that drive.");
            }
        }
        catch (ArgumentException)
        {
            // A place without a drive letter: writing says whether it fits.
        }
    }

    private async Task<ExportText> TextAsync(BoardSnapshot pad, CancellationToken ct)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? sharingName = (await state.LoadAsync<SharingHost.SharingName>(SharingHost.NameKey, ct).ConfigureAwait(false))?.Name;
        return new ExportText(
            [Environment.UserName, Path.GetFileName(profile), Environment.MachineName, sharingName],
            [profile, storage.DataDirectory, pad.Board.ProjectFolder],
            (await variables.LoadAllAsync(ct).ConfigureAwait(false)).Where(v => v.IsSecret).Select(padVariables.Reveal));
    }

    private (string Path, long Bytes)? FindFile(string stored)
    {
        try
        {
            var file = new FileInfo(vault.ResolveAbsolutePath(stored));
            return file.Exists ? (file.FullName, file.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private async Task WriteDataAsync(ExportedPad pad, MaswaddaStorageOptions options, CancellationToken ct)
    {
        Directory.CreateDirectory(options.VaultDirectory);
        var connections = new SqliteConnectionFactory(options);
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            await new SqliteSchemaMigrator(options, connections, NullLogger<SqliteSchemaMigrator>.Instance).InitializeAsync(ct).ConfigureAwait(false);
            await new SqliteBoardRepository(connections).SaveAsync(pad.Board, ct).ConfigureAwait(false);
            await new SqliteCanvasItemRepository(connections, NullLogger<SqliteCanvasItemRepository>.Instance).SaveBatchAsync(pad.Cards, ct).ConfigureAwait(false);
            var lines = new SqliteConnectionRepository(connections);
            foreach (CanvasConnection line in pad.Lines)
            {
                await lines.SaveAsync(line, ct).ConfigureAwait(false);
            }

            var names = new SqliteVariableRepository(connections);
            foreach (PadVariable variable in pad.Variables)
            {
                await names.SaveAsync(variable, null, clock.UtcNow, ct).ConfigureAwait(false);
            }

            // How it looks, one by one. Every other setting starts as in a new Maswadda.
            AppSettings here = settings.Current;
            using var there = new SqliteSettingsService(connections, NullLogger<SqliteSettingsService>.Instance, clock);
            await there.SaveAsync(new AppSettings
            {
                Theme = here.Theme,
                DefaultRtlText = here.DefaultRtlText,
                DefaultFontSize = here.DefaultFontSize,
                DefaultGridSnap = here.DefaultGridSnap,
                GridSize = here.GridSize,
                ZoomStep = here.ZoomStep,
                DefaultShowCodeLineNumbers = here.DefaultShowCodeLineNumbers,
                WrapCodeLines = here.WrapCodeLines,
                ElementsToolbarLayout = here.ElementsToolbarLayout,
                EnableAiFeatures = here.EnableAiFeatures
            }, ct).ConfigureAwait(false);

            // One file, without what SQLite keeps beside an open database.
            await using SqliteCommand finish = connection.CreateCommand();
            finish.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await finish.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await connection.CloseAsync().ConfigureAwait(false);
            SqliteConnection.ClearPool(connection);
        }
    }

    /// <summary>The name and icon of its window. The place on this PC's screens and the shortcuts stay.</summary>
    private async Task WriteWindowAsync(AppTarget here, AppTarget there, AppWindowSettings window, MaswaddaStorageOptions options, CancellationToken ct)
    {
        var icons = new AppIcons(storage.DataDirectory);
        if (window.Icon == AppIconKind.Picture && File.Exists(icons.PictureOf(here)))
        {
            string picture = new AppIcons(options.DataDirectory).PictureOf(there);
            Directory.CreateDirectory(Path.GetDirectoryName(picture)!);
            File.Copy(icons.PictureOf(here), picture);
        }

        ct.ThrowIfCancellationRequested();
        await new AppWindowSettingsStore(new JsonFileUiStateStore(options, NullLogger<JsonFileUiStateStore>.Instance))
            .SaveAsync(there, new AppWindowSettings { Name = window.Name, Icon = window.Icon, Emoji = window.Emoji, IsOnTop = window.IsOnTop, HasToolbar = window.HasToolbar }).ConfigureAwait(false);
    }

    /// <summary>A virus scanner can hold new program files for a moment, and then Windows does not rename their folder.</summary>
    private static async Task MoveAsync(string making, string result, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(making, result);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 40 && !Directory.Exists(result) && !File.Exists(result))
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Only the folder this export made, under a name nobody else has.</summary>
    private static async Task RemoveAsync(string making)
    {
        for (int attempt = 0; attempt < 20 && Directory.Exists(making); attempt++)
        {
            try
            {
                Directory.Delete(making, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Safe for several threads.</summary>
    private sealed class Copying(long total, IProgress<double>? progress)
    {
        private readonly Lock _gate = new();
        private long _done;
        private int _percent;
        private long _written;

        /// <summary>Without the published files.</summary>
        public long Written => Interlocked.Read(ref _written);

        /// <summary>The content only: no dates, no owner and no mark of where it came from.</summary>
        public async Task FileAsync(string source, string target, CancellationToken ct, bool isPublished = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
            byte[] buffer = new byte[(int)Math.Clamp(from.Length, 1, Buffer)];
            int read;
            while ((read = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                Interlocked.Add(ref _written, isPublished ? 0 : read);
                Add(read);
            }
        }

        public void Add(long bytes)
        {
            lock (_gate)
            {
                _done += bytes;
                int percent = (int)Math.Min(99, _done * 100 / Math.Max(1, total));
                if (percent > _percent)
                {
                    _percent = percent;
                    progress?.Report(percent / 100.0);
                }
            }
        }
    }
}
