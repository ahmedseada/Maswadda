using System.Text.Json;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <param name="IsExpanded">Windows fills in the names in it, such as %SystemRoot%.</param>
internal sealed record SystemVariable(string Value, bool IsExpanded = false)
{
    public override string ToString() => "system variable";
}

/// <summary>What concerns the whole computer: its system variables, and IIS as a whole.</summary>
internal interface IComputer
{
    SystemVariable? Read(string name);

    /// <param name="variable">Null takes it away.</param>
    void Write(string name, SystemVariable? variable);

    /// <summary>Stops IIS with its process activation service, which holds the system variables, and starts what ran before.</summary>
    void RestartIis();

    /// <summary>When the process activation service started; null when it does not run or Windows does not say.</summary>
    DateTimeOffset? IisStart();
}

/// <summary>Windows' system variables. Only what the user set in the window is changed, and the value before is kept.</summary>
internal sealed partial class IisWork
{
    private const string OldValues = "_system-variables.json";

    /// <param name="Old">Before a card changed it; null when there was none.</param>
    /// <param name="Written">What a card wrote last.</param>
    private sealed record Replaced(string Name, SystemVariable? Old, string Written);

    /// <summary>Only administrators can read what is in this folder, because old values can be secrets.</summary>
    private string OldValuesFile => Path.Combine(places.Installed, OldValues);

    private IComputer Computer => computer ?? throw new DeployException("This helper can't change this computer.");

    public IReadOnlyList<ComputerVariable> ComputerVariables() => [.. ReplacedSoFar().Where(r => Computer.Read(r.Name)?.Value == r.Written).Select(r => new ComputerVariable(r.Name, r.Old is not null))];

    public void SetComputerVariables(IReadOnlyList<VariableChange> changes)
    {
        Check(changes, inWindows: true);
        if (changes.Any(c => string.IsNullOrEmpty(c.Value)))
        {
            throw new DeployException("Give each variable a value.");
        }

        foreach (VariableChange change in changes)
        {
            SystemVariable? now = Computer.Read(change.Name);
            if (now?.Value == change.Value)
            {
                continue;
            }

            // Kept before it is changed. Somebody else's change since is what comes back then.
            List<Replaced> all = ReplacedSoFar();
            Replaced? known = all.Find(r => Names.Same(r.Name, change.Name));
            SystemVariable? old = known is not null && known.Written == now?.Value ? known.Old : now;
            all.RemoveAll(r => Names.Same(r.Name, change.Name));
            KeepReplaced([.. all, new Replaced(change.Name, old, change.Value!)]);
            Computer.Write(change.Name, new SystemVariable(change.Value!));
        }
    }

    public void PutComputerVariableBack(string name)
    {
        List<Replaced> all = ReplacedSoFar();
        Replaced replaced = all.Find(r => Names.Same(r.Name, name)) ?? throw new DeployException($"No Deploy card changed {name} on this computer.");
        if (Computer.Read(replaced.Name)?.Value != replaced.Written)
        {
            throw new DeployException($"Somebody else changed {name} since. It stays as it is.");
        }

        Computer.Write(replaced.Name, replaced.Old);
        all.Remove(replaced);
        KeepReplaced(all);
    }

    public void RestartIis() => Computer.RestartIis();

    public DateTimeOffset? IisStart() => Computer.IisStart();

    private List<Replaced> ReplacedSoFar()
    {
        try
        {
            return File.Exists(OldValuesFile) ? [.. (JsonSerializer.Deserialize<Replaced[]>(File.ReadAllBytes(OldValuesFile)) ?? []).Where(r => r is { Name.Length: > 0, Written: not null })] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void KeepReplaced(IReadOnlyList<Replaced> all)
    {
        if (all.Count == 0)
        {
            File.Delete(OldValuesFile);
            return;
        }

        rights.Secure(places.Installed, everyoneReads: false);
        string next = OldValuesFile + ".new";
        File.WriteAllBytes(next, []);
        rights.LetReadFile(next, []);
        File.WriteAllBytes(next, JsonSerializer.SerializeToUtf8Bytes(all));
        File.Move(next, OldValuesFile, overwrite: true);
    }
}
