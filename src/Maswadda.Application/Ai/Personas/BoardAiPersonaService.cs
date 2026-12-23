using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Ai.Personas;

/// <summary>
/// Per-pad AI persona settings (L3.26): the preset library (built-in + custom), the persona chosen for each pad, and
/// the active pad's persona that every AI action reads through <see cref="IAiPersonaContext"/>.
/// </summary>
public sealed class BoardAiPersonaService : IAiPersonaContext
{
    private readonly IAiPersonaRepository _repository;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<BoardAiPersonaService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Guid? _activeBoardId;
    private AiPersona? _activePersona;

    public BoardAiPersonaService(
        IAiPersonaRepository repository,
        IDateTimeProvider clock,
        ILogger<BoardAiPersonaService>? logger = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? NullLogger<BoardAiPersonaService>.Instance;
    }

    /// <inheritdoc />
    public event EventHandler? ActivePersonaChanged;

    /// <inheritdoc />
    public Guid? ActiveBoardId => _activeBoardId;

    /// <inheritdoc />
    public AiPersona? ActivePersona => _activePersona;

    public IReadOnlyList<AiPersona> BuiltInPresets => AiPersonaPresets.All;

    /// <summary>Built-in presets first, then custom presets by name.</summary>
    public async Task<IReadOnlyList<AiPersona>> GetAllPresetsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<AiPersona> custom = await _repository.GetCustomPersonasAsync(ct).ConfigureAwait(false);
        return [.. AiPersonaPresets.All, .. custom.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The persona chosen for a pad, or null when none (or when its custom preset was deleted).</summary>
    public async Task<AiPersona?> GetBoardPersonaAsync(Guid boardId, CancellationToken ct = default)
    {
        string? id = await _repository.GetBoardPersonaIdAsync(boardId, ct).ConfigureAwait(false);
        return await ResolveAsync(id, ct).ConfigureAwait(false);
    }

    /// <summary>Chooses (or clears, with null) the persona for a pad. Updates the active persona when it is the active pad.</summary>
    public async Task SetBoardPersonaAsync(Guid boardId, string? personaId, CancellationToken ct = default)
    {
        AiPersona? persona = await ResolveAsync(personaId, ct).ConfigureAwait(false);
        if (personaId is not null && persona is null)
        {
            throw new InvalidOperationException("That persona no longer exists.");
        }

        await _repository.SetBoardPersonaIdAsync(boardId, persona?.Id, _clock.UtcNow, ct).ConfigureAwait(false);
        if (_activeBoardId == boardId)
        {
            SetActive(boardId, persona);
        }
    }

    /// <summary>Saves a custom preset. A built-in or new persona gets a fresh id, so built-ins are never overwritten.</summary>
    public async Task<AiPersona> SaveCustomPresetAsync(AiPersona persona, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(persona);
        AiPersona normalized = persona.Normalized();
        string? problem = normalized.Validate();
        if (problem is not null)
        {
            throw new ArgumentException(problem, nameof(persona));
        }

        bool isNew = normalized.IsBuiltIn || AiPersonaPresets.IsBuiltInId(normalized.Id) || !Guid.TryParse(normalized.Id, out _);
        AiPersona toSave = normalized with
        {
            Id = isNew ? Guid.NewGuid().ToString("D") : normalized.Id,
            IsBuiltIn = false
        };

        await _repository.SaveCustomPersonaAsync(toSave, _clock.UtcNow, ct).ConfigureAwait(false);
        if (_activePersona is not null && _activePersona.Id == toSave.Id)
        {
            SetActive(_activeBoardId, toSave);
        }

        return toSave;
    }

    /// <summary>Deletes a custom preset; pads that used it fall back to "No persona".</summary>
    public async Task DeleteCustomPresetAsync(string personaId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(personaId) || AiPersonaPresets.IsBuiltInId(personaId))
        {
            throw new InvalidOperationException("Built-in personas can't be deleted.");
        }

        await _repository.DeleteCustomPersonaAsync(personaId, ct).ConfigureAwait(false);
        if (_activePersona?.Id == personaId)
        {
            SetActive(_activeBoardId, null);
        }
    }

    /// <summary>Called when the user switches pads: loads that pad's persona as the active one.</summary>
    public async Task SetActiveBoardAsync(Guid? boardId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AiPersona? persona = null;
            if (boardId is { } id)
            {
                try
                {
                    persona = await GetBoardPersonaAsync(id, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A broken settings row must never block pad switching; AI simply runs without a persona.
                    _logger.LogWarning(ex, "Could not load the AI persona for pad {BoardId}.", id);
                }
            }

            SetActive(boardId, persona);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<AiPersona?> ResolveAsync(string? personaId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(personaId))
        {
            return null;
        }

        AiPersona? builtIn = AiPersonaPresets.Find(personaId);
        if (builtIn is not null)
        {
            return builtIn;
        }

        IReadOnlyList<AiPersona> custom = await _repository.GetCustomPersonasAsync(ct).ConfigureAwait(false);
        return custom.FirstOrDefault(p => string.Equals(p.Id, personaId, StringComparison.OrdinalIgnoreCase));
    }

    private void SetActive(Guid? boardId, AiPersona? persona)
    {
        bool changed = _activeBoardId != boardId || !Equals(_activePersona, persona);
        _activeBoardId = boardId;
        _activePersona = persona;
        if (changed)
        {
            ActivePersonaChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
