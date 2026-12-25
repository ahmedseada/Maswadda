namespace Maswadda.Application.Elements;

/// <summary>Stored data of an Environment card: only which environment it shows. The services themselves are in the app's database.</summary>
public sealed record EnvironmentElementData
{
    /// <summary>Null for all services.</summary>
    public Guid? EnvironmentId { get; init; }
}

/// <summary>
/// Core of the Environment card. Its texts are empty: paths and commands of this computer belong in no copy, export, search
/// or answer to an agent.
/// </summary>
public sealed class EnvironmentElementCore : ElementCoreBase<EnvironmentElementData>
{
    public EnvironmentElementCore(EnvironmentElementData? data = null)
        : base(data ?? new EnvironmentElementData())
    {
    }

    public static EnvironmentElementCore Load(string? stored) => new(LoadData(stored, () => new EnvironmentElementData()));

    public void SetEnvironment(Guid? id) => Data = Data with { EnvironmentId = id };

    public override string ToPlainText() => string.Empty;
}
