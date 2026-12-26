namespace Maswadda.Application.Variables;

/// <summary>One variable of a pad, or of the whole app when <see cref="BoardId"/> is null.</summary>
public sealed record PadVariable
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? BoardId { get; init; }
    public required string Name { get; init; }

    /// <summary>The value as it is stored: encrypted for a secret, plain otherwise.</summary>
    public string Stored { get; init; } = string.Empty;

    public string? Description { get; init; }
    public bool IsSecret { get; init; }

    /// <summary>Typing its name on a card offers to put the value in its place. Never true for a secret.</summary>
    public bool IsQuickWord { get; init; }

    /// <summary>Name only: a record's own text would put the value in logs.</summary>
    public override string ToString() => $"variable {Name}";
}

/// <summary>Where the variables are kept.</summary>
public interface IVariableRepository
{
    Task<IReadOnlyList<PadVariable>> LoadAllAsync(CancellationToken ct = default);

    /// <summary>Adds or changes one; <paramref name="replacedId"/>, when given, is deleted in the same transaction.</summary>
    Task SaveAsync(PadVariable variable, Guid? replacedId, DateTimeOffset now, CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

/// <summary>A piece of a shown text: plain text (<see cref="Name"/> null), a value, or the name of a secret.</summary>
public readonly record struct VariablePiece(string Text, string? Name = null, bool IsSecret = false);
