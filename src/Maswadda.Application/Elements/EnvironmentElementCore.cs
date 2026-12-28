using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of an Environment card: only which environment it shows. The services themselves are in the app's database.</summary>
public sealed record EnvironmentElementData
{
    /// <summary>Null for all services, or for none when the list is the card's own.</summary>
    public Guid? EnvironmentId { get; init; }

    /// <summary>The card has a list of its own: it starts empty, and its environment is made with the first service.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Own { get; init; }

    /// <summary>For a copied card: whose services its own environment gets when it is made.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CopyOf { get; init; }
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

    /// <summary>A new card: a list of its own with nothing in it.</summary>
    public static EnvironmentElementCore Empty() => new(new EnvironmentElementData { Own = true });

    /// <summary>
    /// The text of a copied card. A list of the card's own is copied too, so a change in one never shows in the other; a chosen
    /// environment and "all services" are meant to be the same on every card.
    /// </summary>
    public static string? TextOfCopy(string? stored) =>
        Load(stored) is { Data: { Own: true, EnvironmentId: { } id } data }
            ? new EnvironmentElementCore(data with { EnvironmentId = Guid.NewGuid(), CopyOf = id }).Save()
            : stored;

    /// <summary>Shows an environment that other cards can show too; null for all services.</summary>
    public void SetEnvironment(Guid? id) => Data = new EnvironmentElementData { EnvironmentId = id };

    /// <summary>Makes an environment the card's own list; null empties it.</summary>
    public void SetOwn(Guid? id) => Data = new EnvironmentElementData { EnvironmentId = id, Own = true };

    public override string ToPlainText() => string.Empty;
}
