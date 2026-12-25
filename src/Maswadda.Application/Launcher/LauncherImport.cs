namespace Maswadda.Application.Launcher;

/// <summary>What an import would add: only what is not there yet.</summary>
/// <param name="KnownApps">Apps that were imported before and stay as they are.</param>
public sealed record LauncherImport(LauncherData New, int KnownApps, int KnownEnvironments)
{
    public bool IsEmpty => New.Types.Count + New.Ides.Count + New.Apps.Count + New.Environments.Count == 0;

    /// <summary>
    /// Compares what was read with what is there. Apps, IDEs and environments are known by their import key, so one that
    /// the user renamed meanwhile is not added again; types also by their name, so ".NET" is not there twice.
    /// </summary>
    public static LauncherImport Plan(LauncherData read, LauncherData now)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(now);

        // From an id in the file to the id it has here.
        var ids = new Dictionary<Guid, Guid>();
        List<LauncherAppType> types = [];
        foreach (LauncherAppType type in read.Types)
        {
            LauncherAppType? known = now.Types.FirstOrDefault(t => t.ImportKey == type.ImportKey)
                ?? now.Types.Concat(types).FirstOrDefault(t => string.Equals(t.Name, type.Name, StringComparison.OrdinalIgnoreCase));
            ids[type.Id] = known?.Id ?? type.Id;
            if (known is null)
            {
                types.Add(type with { Order = now.Types.Count + types.Count });
            }
        }

        List<LauncherIde> ides = [];
        foreach (LauncherIde ide in read.Ides)
        {
            Guid? typeId = Here(ide.TypeId);
            LauncherIde? known = now.Ides.Concat(ides).FirstOrDefault(i => i.ImportKey == ide.ImportKey
                || (i.TypeId == typeId && string.Equals(i.Program, ide.Program, StringComparison.OrdinalIgnoreCase) && string.Equals(i.Name, ide.Name, StringComparison.OrdinalIgnoreCase)));
            if (known is null)
            {
                ides.Add(ide with { TypeId = typeId, IsDefault = ide.IsDefault && !now.Ides.Any(i => i.TypeId == typeId && i.IsDefault) });
            }
        }

        List<LauncherApp> apps = [];
        foreach (LauncherApp app in read.Apps)
        {
            LauncherApp? known = now.Apps.FirstOrDefault(a => a.ImportKey == app.ImportKey);
            ids[app.Id] = known?.Id ?? app.Id;
            if (known is null)
            {
                // The type of the same name here may start its apps in another way: then the app keeps its old command as its own.
                Guid? typeId = Here(app.TypeId);
                string before = read.Type(app.TypeId)?.StartCommand ?? string.Empty;
                bool same = before.Length == 0 || app.StartCommand.Length > 0 || (now.Type(typeId)?.StartCommand ?? before) == before;
                apps.Add(app with { TypeId = typeId, Order = now.Apps.Count + apps.Count, StartCommand = same ? app.StartCommand : before });
            }
        }

        List<LauncherEnvironment> environments = [];
        foreach (LauncherEnvironment environment in read.Environments.Where(e => now.Environments.All(k => k.ImportKey != e.ImportKey)))
        {
            environments.Add(environment with
            {
                Order = now.Environments.Count + environments.Count,
                Apps = [.. environment.Apps.Where(a => ids.ContainsKey(a.AppId)).Select(a => a with { AppId = ids[a.AppId] }).DistinctBy(a => a.AppId)]
            });
        }

        return new LauncherImport(new LauncherData(types, ides, apps, environments), read.Apps.Count - apps.Count, read.Environments.Count - environments.Count);

        Guid? Here(Guid? id) => id is { } value && ids.TryGetValue(value, out Guid here) ? here : null;
    }
}
