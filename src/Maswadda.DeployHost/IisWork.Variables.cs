using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>The environment variables of installed apps. They belong to one app and never to its pool, because pools are shared.</summary>
internal sealed partial class IisWork
{
    public IReadOnlyList<IisVariable> Variables(Guid projectId)
    {
        InstalledEntry entry = Find(projectId);
        if (entry.Project.Kind != DeployKind.AspNetCore)
        {
            return [];
        }

        string folder = LiveFolder(entry, iis.Read());
        IReadOnlyList<CardVariable> set = WebConfig.SetVariablesOf(folder);
        return
        [
            .. WebConfig.VariablesOf(folder).DistinctBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v =>
            {
                CardVariable? by = set.FirstOrDefault(s => s.Value is not null && Names.Same(s.Name, v.Key));
                bool isSecret = by?.IsSecret ?? VariableRules.LooksSecret(v.Key, v.Value);
                return new IisVariable(v.Key, isSecret ? null : v.Value, isSecret, by is not null, by?.SetAt ?? default, by?.IsOfProject ?? false);
            })
        ];
    }

    public string? Variable(Guid projectId, string name) =>
        WebConfig.VariablesOf(LiveFolder(Find(projectId), iis.Read())).Where(v => Names.Same(v.Key, name)).Select(v => v.Value).FirstOrDefault();

    /// <summary>
    /// Writes them into the version that runs, and leaves its pool alone. The ASP.NET Core module sees the changed file and starts the app
    /// again. A module of today does that by recycling its whole process (RecycleApplicationFromManager with its shutdown delay, one second
    /// unless it is set), so the other apps of the pool start again too; older ones end only this app. An app that ran before and does not
    /// start with them gets its old values back.
    /// </summary>
    public async Task<VariableResult> SetVariablesAsync(Guid projectId, IReadOnlyList<VariableChange> changes, CancellationToken ct)
    {
        Check(changes);
        InstalledEntry entry = Find(projectId);
        if (entry.Project.Kind != DeployKind.AspNetCore)
        {
            throw new DeployException("Its files are given out as they are. Variables are for its build: publish it again.");
        }

        StoredIis now = iis.Read();
        string folder = LiveFolder(entry, now);
        entry = entry with { Project = entry.Project with { LiveVersion = Live(entry, now)! } };
        if (entry.IsTheirs(entry.Project.LiveVersion))
        {
            throw new DeployException("What runs now was there before Maswadda, and its files stay as they are. Deploy the project first.");
        }

        StoredApplication application = now.Site(entry.Project.Target.Site)!.At(entry.Project.Target.Path)!;
        bool ran = (await StatusAsync([projectId], ct).ConfigureAwait(false))[projectId].State is DeployState.Running or DeployState.Deployed;
        ct.ThrowIfCancellationRequested();

        // An account that the pool had before can still be among the readers.
        Grant(PoolIn(now, application.Pool), entry.Project.Kind, folder, LogsOf(entry));
        string[] own = WithOwnConfig(entry);
        IReadOnlyList<CardVariable> before = WebConfig.SetVariablesOf(folder);
        IReadOnlyList<CardVariable> wanted = Merge(before, changes, always: true);
        DeployStatus status = await WriteAsync(wanted).ConfigureAwait(false);
        if (!ran || status.State != DeployState.FailedToStart)
        {
            // The backup gets them when it goes live. Until then it keeps no secret that was replaced.
            foreach (string other in entry.Folders.Keys.Where(v => !entry.IsTheirs(v)).Select(v => FolderOf(entry, v)).Where(f => !Names.Same(f, folder)))
            {
                Carry(folder, other, _ => { });
            }

            _list.Save(WithConfigTimes(Find(projectId), own));
            return new VariableResult(status);
        }

        // The old values, with the time of now: the refused ones must not come back with the next deploy.
        VariableChange[] written = [.. changes.Where(c => c.Reach != VariableReach.Nowhere && wanted.Any(w => Names.Same(w.Name, c.Name) && w.SetAt == c.SetAt))];
        IReadOnlyList<CardVariable> kept =
        [
            .. before.Where(b => !written.Any(c => Names.Same(c.Name, b.Name))),
            .. written.Select(c => (before.FirstOrDefault(b => Names.Same(b.Name, c.Name)) ?? new CardVariable(c.Name, null, c.IsSecret, c.SetAt, c.IsOfProject)) with { SetAt = c.SetAt })
        ];
        DeployStatus back = await WriteAsync(kept).ConfigureAwait(false);
        _list.Save(WithConfigTimes(Find(projectId), own));
        return new VariableResult(back, status.Reason ?? "The app did not start.");

        async Task<DeployStatus> WriteAsync(IReadOnlyList<CardVariable> variables)
        {
            // The pool goes on, so no process of it has to end.
            Handover handover = BeginHandover(application.Pool) with { Old = [] };
            WebConfig.SetVariables(folder, variables);
            return await FinishAsync(entry, handover, _ => { }, ct).ConfigureAwait(false);
        }
    }

    /// <param name="now">What is set in IIS.</param>
    /// <param name="always">The user says it now. Otherwise what was said later counts, and a card's value never replaces a project's own.</param>
    internal static IReadOnlyList<CardVariable> Merge(IReadOnlyList<CardVariable> now, IReadOnlyList<VariableChange> changes, bool always)
    {
        List<CardVariable> all = [.. now];
        foreach (VariableChange change in changes)
        {
            int at = all.FindIndex(v => Names.Same(v.Name, change.Name));
            if (change.Reach != VariableReach.Given)
            {
                bool isOfCard = at >= 0 && all[at].Value is not null && (!all[at].IsOfProject || change.Decides);
                if (change.Reach == VariableReach.Nowhere && isOfCard && (always || change.SetAt >= all[at].SetAt))
                {
                    all.RemoveAt(at); // without a word about it, so a version that reads it can get it again
                }

                if (change.Reach == VariableReach.Nowhere || !isOfCard)
                {
                    continue;
                }
            }

            if (at >= 0 && !always && (change.SetAt <= all[at].SetAt || (all[at] is { IsOfProject: true, Value: not null } && !change.IsOfProject && !change.Decides)))
            {
                continue;
            }

            var variable = new CardVariable(change.Name, change.Value, change.IsSecret, change.SetAt, change.IsOfProject);
            if (at >= 0)
            {
                all[at] = variable;
            }
            else
            {
                all.Add(variable);
            }
        }

        return all;
    }

    /// <summary>The window checks too, but is not trusted. The text never repeats a value.</summary>
    private static void Check(IReadOnlyList<VariableChange> changes, bool inWindows = false)
    {
        if (changes.Count > VariableRules.MaxAtOnce || changes.DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Count() != changes.Count)
        {
            throw new DeployException("These are too many variables at once, or one is there twice.");
        }

        foreach (VariableChange change in changes)
        {
            if (((inWindows ? VariableRules.ProblemOfNameInWindows(change.Name) : VariableRules.ProblemOfName(change.Name)) ?? (change.Value is null ? null : VariableRules.ProblemOfValue(change.Value))) is { } problem)
            {
                throw new DeployException(problem);
            }
        }
    }

    /// <summary>What was set in one installed version goes to another one of the project.</summary>
    private static void Carry(string from, string to, Action<string> step)
    {
        try
        {
            WebConfig.SetVariables(to, WebConfig.SetVariablesOf(from));
        }
        catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException)
        {
            // A version that cannot be read must not stop the way back to another one.
            step("Warning: the environment variables that were set could not be taken over. Set them again.");
        }
    }

    /// <summary>What was set for the project so far, also when somebody took it out of IIS.</summary>
    private IReadOnlyList<CardVariable> SetBefore(InstalledEntry entry, StoredIis now, Action<string> step)
    {
        try
        {
            string last = Live(entry, now) ?? entry.Project.LiveVersion;
            if (entry.IsTheirs(last))
            {
                if (entry.Project.Versions.FirstOrDefault(v => !entry.IsTheirs(v.Id))?.Id is not { } ours)
                {
                    return [];
                }

                last = ours;
            }

            string folder = FolderOf(entry, last);
            return File.Exists(Path.Combine(folder, "web.config")) ? WebConfig.SetVariablesOf(folder) : [];
        }
        catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException or KeyNotFoundException)
        {
            step("Warning: the environment variables that were set could not be taken over. Set them again.");
            return [];
        }
    }

    private string LiveFolder(InstalledEntry entry, StoredIis now) =>
        Live(entry, now) is { } live ? FolderOf(entry, live) : throw new DeployException("This project is not at its place in IIS any more. Deploy it again.");
}
