namespace Maswadda.Application.Ai.Personas;

/// <summary>
/// The persona of the pad the user is working on. AI adapters read it through <see cref="Prompts.IAiPromptComposer"/>,
/// so every AI action on a pad uses the pad's persona without each caller passing it.
/// </summary>
public interface IAiPersonaContext
{
    Guid? ActiveBoardId { get; }

    /// <summary>The active pad's persona, or null for "No persona".</summary>
    AiPersona? ActivePersona { get; }

    event EventHandler? ActivePersonaChanged;
}

/// <summary>Persistence of per-pad AI settings (<c>board_ai_settings</c>) and custom persona presets (<c>ai_personas</c>).</summary>
public interface IAiPersonaRepository
{
    /// <summary>The persona id chosen for a pad, or null when the pad has none.</summary>
    Task<string?> GetBoardPersonaIdAsync(Guid boardId, CancellationToken ct = default);

    /// <summary>Stores (or clears, with null) the persona chosen for a pad.</summary>
    Task SetBoardPersonaIdAsync(Guid boardId, string? personaId, DateTimeOffset now, CancellationToken ct = default);

    Task<IReadOnlyList<AiPersona>> GetCustomPersonasAsync(CancellationToken ct = default);

    /// <summary>Inserts or updates a custom persona preset.</summary>
    Task SaveCustomPersonaAsync(AiPersona persona, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Deletes a custom preset and clears it from every pad that used it.</summary>
    Task DeleteCustomPersonaAsync(string personaId, CancellationToken ct = default);
}
