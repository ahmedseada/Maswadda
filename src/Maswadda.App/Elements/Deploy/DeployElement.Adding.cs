using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.TestServers;

namespace Maswadda.App.Elements;

/// <summary>How projects come onto the card, and the question before something is done with them.</summary>
public sealed partial class DeployElementViewModel
{
    private const int MaxAdded = 50;

    private DeployAsk? _ask;

    public ICommand AddFolderCommand { get; private set; } = null!;

    public ICommand AddFileCommand { get; private set; } = null!;

    public ICommand PasteCommand { get; private set; } = null!;

    public static string AskAllText => "Asks which projects, with which environment, and whether to publish, deploy or both";

    /// <summary>Asks what to do with which projects of the list.</summary>
    public ICommand AskAllCommand { get; private set; } = null!;

    /// <summary>The question on the card.</summary>
    public DeployAsk? Ask
    {
        get => _ask;
        private set
        {
            if (SetProperty(ref _ask, value))
            {
                Notify(nameof(HasAsk), nameof(ShowsHint));
            }
        }
    }

    public bool HasAsk => Ask is not null;

    /// <summary>The card itself tells a project from a published folder, so nothing here asks which one it is.</summary>
    public IReadOnlyList<ActionDescriptor> AddChoices => new ActionList()
        .Add("deploy.addFolder", "Folder…", AddFolderCommand, ActionGroups.Open, 0, toolTip: "A project, a folder with several, or a folder that is published already", iconKey: "IconFolder")
        .Add("deploy.addFile", "Project File…", AddFileCommand, ActionGroups.Open, 1, iconKey: "IconApp")
        .Add(new ActionDescriptor("deploy.paste", "Paste", PasteCommand) { Group = ActionGroups.Open, Order = 2, IconKey = "IconPaste", Shortcut = "Ctrl+V", ToolTip = "Copied files or folders, or paths as text" })
        .Add(new ActionDescriptor("deploy.addEnvironment", "From an Environment Card") { Group = ActionGroups.Open, Order = 3, IconKey = "IconElementEnvironment", LazyChildren = EnvironmentCards }).Build();

    private void MakeAddCommands()
    {
        AddFolderCommand = new AsyncRelayCommand(() => PickFolder("Choose a project or a published folder") is { } folder ? AddAsync([folder]) : Task.CompletedTask, () => CanUse, ex => Report("Add a Folder", ex));
        AddFileCommand = new AsyncRelayCommand(
            () => Host?.CreateActionContext().Board.CreationServices?.PickFile("Choose the project", "Projects|*.csproj;*.fsproj;*.vbproj;*.sln;*.slnx;package.json;angular.json|All files (*.*)|*.*") is { Length: > 0 } file ? AddAsync([file]) : Task.CompletedTask,
            () => CanUse, ex => Report("Add a Project", ex));
        PasteCommand = new AsyncRelayCommand(PasteFromMenuAsync, () => CanUse, ex => Report("Paste", ex));
        DropCommand = new AsyncRelayCommand<IReadOnlyList<string>>(paths => AddAsync(paths ?? []), _ => CanUse, ex => Report("Add to Deploy", ex));
        AskAllCommand = new AsyncRelayCommand(() => AskAsync(Rows), () => CanUse && Rows.Any(r => r.WhyNotDeploy is null), ex => Report("Publish or Deploy", ex));
    }

    /// <summary>Ctrl+V on the card: files and paths. Anything else is a paste for the pad.</summary>
    public async Task<bool> PasteAsync()
    {
        // Cards that were copied on a pad are for the pad, also when their text happens to be a path.
        ClipboardPayload? clip = CanUse && GetAppService<IClipboardPort>() is { } clipboard && await clipboard.GetCardsAsync() is null ? await clipboard.InspectClipboardAsync() : null;
        IReadOnlyList<string> found = clip?.Kind switch
        {
            ClipboardPayloadKind.Files => clip.FilePaths ?? [],
            ClipboardPayloadKind.Text => await Task.Run(() => EnvironmentElementViewModel.PathsIn(clip.Text ?? string.Empty)),
            _ => []
        };
        string[] paths = [.. found.Where(p => !LauncherCommand.IsWebAddress(p))];
        if (paths.Length == 0)
        {
            return false;
        }

        await AddAsync(paths);
        return true;
    }

    /// <summary>Looks what the paths are and asks. Nothing is on the card or built before the answer.</summary>
    internal async Task AddAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || Runs is null)
        {
            return;
        }

        ShowPart(null);
        Notice = "Looking…";
        List<string> notes = paths.Count > MaxAdded ? [$"Only the first {MaxAdded} were looked at."] : [];
        List<Found> found = [];
        foreach (string path in paths.Take(MaxAdded))
        {
            Found[] here = await Task.Run(() => FindAsync(path));
            if (IsDisposed || !CanUse)
            {
                return;
            }

            notes.AddRange(here.Select(f => f.Problem).OfType<string>());
            found.AddRange(here.Where(f => f.Problem is null));
        }

        await AskToAddAsync(found, notes);
    }

    /// <summary>The projects of an Environment card, with the names and environments they have there.</summary>
    public async Task AddFromAsync(EnvironmentElementViewModel card)
    {
        ShowPart(null);
        Notice = "Looking…";
        IReadOnlyList<EnvironmentPublishChoice> projects = await card.ProjectsAsync();
        List<Found> found = [];
        foreach (EnvironmentPublishChoice choice in projects)
        {
            found.AddRange(await Task.Run(async () => (await FindAsync(choice.Source)).Select(f => f with { Name = choice.Name, KeepsName = true, Environment = choice.Environment }).ToArray()));
        }

        if (!IsDisposed && CanUse)
        {
            await AskToAddAsync([.. found.Where(f => f.Problem is null)], projects.Count == 0 ? [$"{card.Title} has no project that can be published."] : [.. found.Select(f => f.Problem).OfType<string>()]);
        }
    }

    /// <summary>What a path turned out to be.</summary>
    /// <param name="Folder">Of the project itself, for its name.</param>
    /// <param name="KeepsName">The user gave the name.</param>
    private sealed record Found(string Path, string Name, string Folder, DeployKind Kind, IReadOnlyList<string> Environments, bool IsPublished = false, string? Problem = null, bool KeepsName = false, string Environment = "");

    private async Task AskToAddAsync(IReadOnlyList<Found> found, List<string> notes)
    {
        List<DeployAskItem> items = Ask is { IsAdding: true } open ? [.. open.Items] : [];
        List<string> known = [];
        foreach (Found one in found.DistinctBy(f => Path.TrimEndingDirectorySeparator(f.Path), StringComparer.OrdinalIgnoreCase))
        {
            if (!one.IsPublished && (ElementCore.FindSource(one.Path)?.Name ?? items.FirstOrDefault(i => IisPlaces.Same(i.Source, one.Path))?.Name) is { } name)
            {
                known.Add(name);
                continue;
            }

            items.Add(new DeployAskItem(new DeployProject
            {
                Name = one.KeepsName && !IsUsed(one.Name) ? one.Name : DeployNames.Suggest(one.Name, one.Folder, IsUsed),
                Kind = one.Kind, Source = one.IsPublished ? string.Empty : one.Path, List = CurrentList.Id, Environment = one.Environment
            }, isNew: true, one.Environments, one.IsPublished ? one.Path : null));
        }

        if (known.Count > 0)
        {
            notes.Add($"Already here: {string.Join(", ", known)}");
        }

        DeployAct act = Runs is { } runs ? await runs.LastActAsync() : DeployAct.Publish;
        await OnUiAsync(() =>
        {
            Notice = notes.Count == 0 ? null : string.Join('\n', notes);
            if (items.Count > 0)
            {
                Ask = new DeployAsk(this, items, isAdding: true, act);
            }
        });

        bool IsUsed(string name) => ElementCore.IsUsed(name, CurrentList.Id) || items.Any(i => IisPlaces.Same(i.Name, name));
    }

    /// <summary>Tells a project, a folder with several projects and a published folder apart. Not for the UI thread.</summary>
    private async Task<Found[]> FindAsync(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path.Trim());
        if (Directory.Exists(path) && !PublishPlan.CanPublish(path) && Published(path) is { } site)
        {
            return [site];
        }

        if (Runs?.Publisher is not { } publisher)
        {
            return [Nothing("This Maswadda has no part that publishes projects. Add a published folder.")];
        }

        try
        {
            return [await ProjectAsync(path)];
        }
        catch (DeployException ex)
        {
            // Several projects are in it: the user ticks those that are meant.
            List<Found> several = [];
            foreach (string source in PublishPlan.CanPublish(path) ? LauncherGuess.For(path, LauncherGuess.DefaultTypes).Apps.Select(SourceOf).Distinct(StringComparer.OrdinalIgnoreCase) : [])
            {
                try
                {
                    several.Add(await ProjectAsync(source));
                }
                catch (DeployException)
                {
                    // A program, a worker or a library beside them.
                }
            }

            return several.Count > 0 ? [.. several] : [Nothing(Directory.Exists(path) ? ex.Message : $"{Path.GetFileName(path)} is no project and no published folder.")];
        }

        async Task<Found> ProjectAsync(string source)
        {
            PublishChoices choices = await publisher.LookAsync(source).ConfigureAwait(false);
            return new Found(source, choices.Name, FolderOf(source), choices.Kind, choices.Environments);
        }

        Found Nothing(string why) => new(path, string.Empty, path, DeployKind.Static, [], Problem: why);

        static Found? Published(string folder)
        {
            try
            {
                PublishedSite site = PublishedSite.Read(folder);
                return new Found(folder, site.App ?? PublishedSite.NameOf(folder) ?? Path.GetFileName(folder), folder, site.App is null ? DeployKind.Static : DeployKind.AspNetCore, [], IsPublished: true);
            }
            catch (Exception ex) when (ex is TestServerException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // The folder of one of several project files is named with its file.
        static string SourceOf(LauncherApp app) => app.StartCommand.Split('"') is [_, var file, _] && File.Exists(Path.Combine(app.Path, file)) ? Path.Combine(app.Path, file) : app.Path;

        static string FolderOf(string source)
        {
            try
            {
                return PublishPlan.For(source).Folder;
            }
            catch (DeployException)
            {
                return DeployNames.FolderOfSource(source);
            }
        }
    }

    private IReadOnlyList<ActionDescriptor> EnvironmentCards()
    {
        EnvironmentElementViewModel[] cards = [.. (Host as BoardViewModel)?.Items.OfType<EnvironmentElementViewModel>() ?? []];
        return cards.Length == 0 ? [new ActionDescriptor("deploy.noEnvironment", "No Environment card on this pad") { IsEnabled = false }]
            : [.. cards.Select((c, i) => new ActionDescriptor($"deploy.environment.{c.Id}", c.Title.Length > 0 ? c.Title : c.EnvironmentName, new AsyncRelayCommand(() => AddFromAsync(c), () => CanUse, ex => Report("Add from an Environment Card", ex)))
            {
                Order = i, ToolTip = "Its projects, with their names there"
            })];
    }

    private async Task PasteFromMenuAsync()
    {
        if (!await PasteAsync())
        {
            Notice = "Copy a project, a folder or a path first.";
        }
    }

    // ---------------------------------------------------------------- the question

    /// <summary>Asks about projects of the card: which, with which environment, where to, and what.</summary>
    /// <param name="act">What the user clicked; null for what was chosen last.</param>
    public async Task AskAsync(IReadOnlyList<DeployRow> rows, DeployAct? act = null)
    {
        DeployRow[] can = [.. rows.Where(r => r.WhyNotDeploy is null)];
        if (Runs is not { } runs || can.Length == 0)
        {
            return;
        }

        Notice = null;
        DeployAct first = act ?? await runs.LastActAsync();
        DeployAskItem[] items = await Task.WhenAll(can.Select(LookAsync));
        await OnUiAsync(() =>
        {
            if (IsDisposed || !CanUse)
            {
                return;
            }

            if (items.Length > 1 && first == DeployAct.Deploy)
            {
                foreach (DeployAskItem item in items)
                {
                    item.IsChecked = can.Any(r => r.Project.Id == item.Project.Id && r.IsNewestNotLive);
                }
            }

            Ask = new DeployAsk(this, items, isAdding: false, first);
        });

        async Task<DeployAskItem> LookAsync(DeployRow row)
        {
            DeployProject project = row.Project;
            if (project.Source.Length == 0 || runs.Publisher is not { } publisher)
            {
                return new DeployAskItem(project, isNew: false, []);
            }

            try
            {
                return new DeployAskItem(project, isNew: false, (await Task.Run(() => publisher.LookAsync(project.Source))).Environments);
            }
            catch (DeployException ex)
            {
                return new DeployAskItem(project, isNew: false, [], cannotBuild: ex.Message);
            }
        }
    }

    internal void CloseAsk(DeployAsk ask)
    {
        if (Ask == ask)
        {
            Ask = null;
        }
    }

    /// <summary>Does what the button of the question says.</summary>
    /// <param name="act">Null to add the projects and do nothing with them.</param>
    internal async Task AnswerAsync(DeployAsk ask, DeployAct? act)
    {
        if (Ask != ask || Runs is not { } runs || !await ask.CheckAsync(act) || IsDisposed || !CanUse || Ask != ask)
        {
            return;
        }

        (Ask, Notice) = (null, null);
        DeployAskItem[] chosen = [.. ask.Items.Where(i => i.IsChecked)];
        await ApplyAsync(core =>
        {
            if (ask.ListFolder != core.Current.PublishFolder)
            {
                core.ChangeList(core.Current.Id, l => l with { PublishFolder = ask.ListFolder });
            }

            foreach (DeployAskItem item in chosen)
            {
                DeployProject? now = core.Find(item.Project.Id);
                if (now is not null || item.IsNew)
                {
                    core.Put((now ?? item.Project) with { Name = item.CanName ? DeployNames.Clean(item.Name) : (now ?? item.Project).Name, Environment = item.Environment, Folder = item.Own });
                }
            }
        });
        if (act is { } remembered)
        {
            await runs.RememberAsync(remembered);
        }

        foreach (DeployAskItem item in chosen.Where(i => i.Published is not null))
        {
            await TakeFolderAsync(item.Project.Id, item.Published!);
        }

        DeployRow[] rows = [.. Rows.Where(r => chosen.Any(c => c.Project.Id == r.Project.Id))];
        if (act is DeployAct.Deploy or DeployAct.PublishAndDeploy)
        {
            await DeployAllAsync(rows, publishes: act == DeployAct.PublishAndDeploy);
        }
        else if (act == DeployAct.Publish)
        {
            // One after another: projects of one solution build the same libraries.
            foreach (DeployRow row in rows.Where(r => r.Project.Source.Length > 0))
            {
                await PublishAsync(row.Project);
            }
        }
    }

    /// <summary>Takes a published folder as the newest version of a project that is on the card.</summary>
    private async Task TakeFolderAsync(Guid id, string folder)
    {
        if (Runs is not { Files: { } files } runs)
        {
            Notice = "This Maswadda has no place for published files.";
            return;
        }

        PublishedSite site = await Task.Run(() => PublishedSite.Read(folder));
        if (IsDisposed || !CanUse || ElementCore.Find(id) is not { } known)
        {
            return;
        }

        DeployProject project = known with { Kind = site.App is null ? DeployKind.Static : DeployKind.AspNetCore };
        await ApplyAsync(core => core.Put(project));
        await runs.RunAsync(project.Id, DeployState.Publishing, async (run, ct) =>
        {
            ((IProgress<string>)runs.ReportTo(project.Id, run)).Report("Copying the published files…");
            DeployVersion version = await files.AddAsync(Id, project.Id, string.Empty, (to, stop) => DeployRuns.CopyFolderAsync(site.Root.Length == 0 ? folder : Path.Combine(folder, site.Root), to, stop), ct).ConfigureAwait(false);
            await runs.ChangeAsync(Id, $"Add {project.Name}", core => core.AddVersion(core.Find(project.Id) ?? project, version), CancellationToken.None).ConfigureAwait(false);
        });
    }
}
