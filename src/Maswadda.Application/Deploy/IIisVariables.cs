namespace Maswadda.Application.Deploy;

/// <summary>Whether a project gets a value of the card. A secret goes only to those that read it.</summary>
public enum VariableReach
{
    Given = 0,

    /// <summary>Its code can't be looked into, so it is not known: it keeps and follows what it has, and gets nothing new.</summary>
    WhereItIs = 1,

    /// <summary>It does not read it, so it loses it.</summary>
    Nowhere = 2
}

/// <summary>One change of an installed app's variables.</summary>
/// <param name="Value">Null takes it away; a value that the project's own web.config brings comes back then.</param>
/// <param name="SetAt">When the user said so. At a deploy the later word counts, so an older export takes nothing back on a server.</param>
/// <param name="IsOfProject">It is the project's own, which no value of the card replaces.</param>
/// <param name="Decides">It may replace the project's own.</param>
/// <param name="Reach">For a secret of the card.</param>
public sealed record VariableChange(string Name, string? Value, bool IsSecret, DateTimeOffset SetAt, bool IsOfProject = false, bool Decides = false, VariableReach Reach = VariableReach.Given)
{
    public override string ToString() => $"variable {Name}";
}

/// <summary>A variable that IIS gives to an installed app.</summary>
/// <param name="Value">Null for a secret: it is there, and <see cref="IIisVariables.RevealVariableAsync"/> tells it.</param>
/// <param name="IsSet">Set by a Deploy card; otherwise it is from the project's own web.config.</param>
public sealed record IisVariable(string Name, string? Value, bool IsSecret, bool IsSet, DateTimeOffset SetAt = default, bool IsOfProject = false)
{
    public override string ToString() => $"variable {Name}";
}

/// <param name="Status">How the app is now.</param>
/// <param name="Refused">Why it did not start with the new values, so that it has its old ones again; null when it has the new ones.</param>
public sealed record VariableResult(DeployStatus Status, string? Refused = null);

/// <summary>A system variable that a Deploy card changed and can put back. The old value itself stays with the helper.</summary>
public sealed record ComputerVariable(string Name, bool WasThere);

/// <summary>Variables on this computer that only an administrator may read or change; the same helper as <see cref="IIisManager"/>.</summary>
public interface IIisVariables
{
    /// <summary>What the installed copy gets, without the values of secrets.</summary>
    Task<IReadOnlyList<IisVariable>> GetVariablesAsync(Guid projectId, CancellationToken ct = default);

    /// <summary>Only after a click of the user.</summary>
    Task<string?> RevealVariableAsync(Guid projectId, string name, CancellationToken ct = default);

    /// <summary>Changes one installed app and waits until it runs with it. An app that ran and does not start any more gets its old values back.</summary>
    Task<VariableResult> SetVariablesAsync(Guid projectId, IReadOnlyList<VariableChange> changes, CancellationToken ct = default);

    /// <summary>Changes Windows' system variables. Their old values are kept where only administrators can read.</summary>
    Task SetComputerVariablesAsync(IReadOnlyList<VariableChange> changes, CancellationToken ct = default);

    Task<IReadOnlyList<ComputerVariable>> GetComputerVariablesAsync(CancellationToken ct = default);

    /// <summary>Gives a system variable the value back that it had before a Deploy card changed it.</summary>
    Task PutComputerVariableBackAsync(string name, CancellationToken ct = default);

    /// <summary>Since when IIS runs with the system variables that it has now; null when it does not run or it is not known.</summary>
    Task<DateTimeOffset?> GetIisStartAsync(CancellationToken ct = default);

    /// <summary>All websites stop for a moment. Only then IIS gives changed system variables to its apps.</summary>
    Task RestartIisAsync(CancellationToken ct = default);
}
