using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Variables;

/// <summary>
/// All variables, in memory: cards ask for them while they are drawn, so nothing here reads the database after the start.
/// Secrets stay encrypted in memory too and are decrypted only by <see cref="ResolveAsync"/> with secrets and by
/// <see cref="Reveal"/>.
/// </summary>
public sealed partial class PadVariables : IVariableResolver
{
    public const int MaxValue = 20_000;

    /// <summary>What the list shows without scrolling; another letter finds the rest.</summary>
    public const int MaxQuickWords = 8;

    /// <summary>Stands for a filled name while a text is cut into pieces; Unicode never uses it as a character.</summary>
    private const char Cut = '\uFFFF';

    private readonly IVariableRepository _repository;
    private readonly ISecretProtector _protector;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private volatile Snapshot _now = Snapshot.Empty;

    public PadVariables(IVariableRepository repository, ISecretProtector protector, IDateTimeProvider clock, ILogger<PadVariables>? logger = null)
    {
        _repository = repository;
        _protector = protector;
        _clock = clock;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public event Action? Changed;

    // SQLite answers on the thread that asks, whatever its methods are called, so loading and writing go to another one.
    public Task LoadAsync(CancellationToken ct = default) => Task.Run(() => LoadCoreAsync(ct), ct);

    private async Task LoadCoreAsync(CancellationToken ct)
    {
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _now = new Snapshot(await _repository.LoadAllAsync(ct).ConfigureAwait(false));
        }
        finally
        {
            _writing.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>The pad's own variables, then the shared ones, each by name.</summary>
    public IReadOnlyList<PadVariable> For(Guid boardId) =>
        [.. _now.All.Where(v => v.BoardId == boardId || v.BoardId is null)
            .OrderBy(v => v.BoardId is null).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The variable a card of the pad gets for <paramref name="name"/>: the pad's own first, then the shared one.</summary>
    public PadVariable? Find(string name, Guid boardId) => _now.Find(name, boardId) ?? _now.Find(name, null);

    /// <summary>The variable that has this name in exactly this scope.</summary>
    public PadVariable? InScope(string name, Guid? boardId) => _now.Find(name, boardId);

    /// <summary>
    /// The quick words of the pad that begin with <paramref name="typed"/>, the complete one first. Runs for each typed letter.
    /// A pad's own variable hides a shared quick word with its name, also when it is no quick word itself.
    /// </summary>
    public IReadOnlyList<PadVariable> QuickWords(string typed, Guid boardId)
    {
        ArgumentNullException.ThrowIfNull(typed);
        Snapshot now = _now;
        if (now.QuickWords.Length == 0 || typed.Count(char.IsLetterOrDigit) < 2)
        {
            return [];
        }

        return [.. now.QuickWords
            .Where(v => v.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) &&
                (v.BoardId == boardId || (v.BoardId is null && now.Find(v.Name, boardId) is null)))
            .OrderByDescending(v => v.Name.Length == typed.Length).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxQuickWords)];
    }

    /// <summary>The text with its values filled in, for showing, copying and exporting: the names of secrets stay.</summary>
    public string Fill(string? text, Guid boardId) => MayUse(text) ? FillKnown(text!, boardId) : text ?? string.Empty;

    // On its own, because the function below would cost an allocation for every text, also those without "{{".
    private string FillKnown(string text, Guid boardId)
    {
        Snapshot now = _now;
        return VariableSyntax.Replace(text, name =>
            (now.Find(name, boardId) ?? now.Find(name, null)) is { IsSecret: false } found ? found.Stored : null);
    }

    /// <summary><see cref="Fill"/> for Markdown, where some cards write a "_" of a name as "\_".</summary>
    public string FillMarkdown(string markdown, Guid boardId) => Fill(EscapedName().Replace(markdown, use =>
    {
        string plain = use.Value.Replace("\\_", "_", StringComparison.Ordinal);
        return Fill(plain, boardId) == plain ? use.Value : plain;
    }), boardId);

    [GeneratedRegex(@"\{\{[^{}\r\n]*\\_[^{}\r\n]*\}\}")]
    private static partial Regex EscapedName();

    /// <summary>The same as <see cref="Fill"/>, in pieces, so a view can mark the values; null when no variable is used.</summary>
    public IReadOnlyList<VariablePiece>? Split(string? text, Guid boardId) =>
        !MayUse(text) || text!.Contains(Cut, StringComparison.Ordinal) ? null : SplitKnown(text, boardId);

    private List<VariablePiece>? SplitKnown(string text, Guid boardId)
    {
        Snapshot now = _now;
        List<VariablePiece> found = [];
        string rest = VariableSyntax.Replace(text, name =>
        {
            if ((now.Find(name, boardId) ?? now.Find(name, null)) is not { } variable)
            {
                return null;
            }

            found.Add(variable.IsSecret
                ? new VariablePiece("{{" + name + "}}", name, IsSecret: true)
                : new VariablePiece(variable.Stored, name));
            return Cut.ToString();
        });

        if (found.Count == 0)
        {
            return null;
        }

        string[] plain = rest.Split(Cut);
        List<VariablePiece> pieces = new(plain.Length + found.Count);
        for (int i = 0; i < plain.Length; i++)
        {
            if (plain[i].Length > 0)
            {
                pieces.Add(new VariablePiece(plain[i]));
            }

            if (i < found.Count)
            {
                pieces.Add(found[i]);
            }
        }

        return pieces;
    }

    /// <summary>False means the text surely uses no variable; the one test that every text without "{{" costs.</summary>
    public static bool MayUse(string? text) => text is not null && text.Contains("{{", StringComparison.Ordinal);

    public Task<VariableText> ResolveAsync(string? text, Guid boardId, bool withSecrets, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!MayUse(text))
        {
            return Task.FromResult(new VariableText(text ?? string.Empty, [], HasSecret: false));
        }

        List<string> missing = [];
        bool hasSecret = false;
        string filled = VariableSyntax.Replace(text, name =>
        {
            PadVariable? variable = Find(name, boardId);
            if (variable is { IsSecret: true } && !withSecrets)
            {
                return null;
            }

            string? value = variable is null ? null : variable.IsSecret ? Reveal(variable) : variable.Stored;
            if (value is null)
            {
                if (!missing.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    missing.Add(name);
                }

                return null;
            }

            hasSecret |= variable!.IsSecret;
            return value;
        });
        return Task.FromResult(new VariableText(filled, missing, hasSecret));
    }

    /// <summary>The plain value; null when a secret can't be read by this Windows user (a database copied from elsewhere).</summary>
    public string? Reveal(PadVariable variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        if (!variable.IsSecret || variable.Stored.Length == 0)
        {
            return variable.Stored;
        }

        try
        {
            return _protector.Unprotect(variable.Stored);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException)
        {
            _logger.LogWarning(ex, "The secret variable {Id} could not be decrypted for this Windows account.", variable.Id);
            return null;
        }
    }

    /// <summary>
    /// Adds or changes a variable. <paramref name="value"/> null keeps the value it has. When another variable has the name
    /// in the same scope, it is replaced only with <paramref name="replace"/>; otherwise this throws.
    /// </summary>
    public Task<PadVariable> SaveAsync(PadVariable variable, string? value, bool replace = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(variable);
        return Task.Run(() => SaveCoreAsync(variable, value, replace, ct), ct);
    }

    private async Task<PadVariable> SaveCoreAsync(PadVariable variable, string? value, bool replace, CancellationToken ct)
    {
        if (!VariableSyntax.IsName(variable.Name))
        {
            throw new ArgumentException("A name starts with a letter and has only letters, digits, \"_\", \"-\" and \".\".", nameof(variable));
        }

        await _writing.WaitAsync(ct).ConfigureAwait(false);
        PadVariable saved;
        try
        {
            Snapshot now = _now;
            PadVariable? before = now.All.FirstOrDefault(v => v.Id == variable.Id);
            string plain = value ?? (before is null ? string.Empty : Reveal(before))
                ?? throw new InvalidOperationException("This secret can't be read by this Windows user. Type its value again.");
            if (plain.Length > MaxValue)
            {
                throw new ArgumentException($"A value can have at most {MaxValue:N0} characters.", nameof(value));
            }

            PadVariable? other = now.Find(variable.Name, variable.BoardId);
            other = other?.Id == variable.Id ? null : other;
            if (other is not null && !replace)
            {
                throw new InvalidOperationException($"There is already a variable named {variable.Name} there.");
            }

            saved = variable with
            {
                Stored = variable.IsSecret && plain.Length > 0 ? _protector.Protect(plain) : plain,
                IsQuickWord = variable.IsQuickWord && !variable.IsSecret,
                Description = string.IsNullOrWhiteSpace(variable.Description) ? null : variable.Description.Trim()
            };
            await _repository.SaveAsync(saved, other?.Id, _clock.UtcNow, ct).ConfigureAwait(false);
            _now = new Snapshot([.. now.All.Where(v => v.Id != saved.Id && v.Id != other?.Id), saved]);
        }
        finally
        {
            _writing.Release();
        }

        Changed?.Invoke();
        return saved;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.Run(() => DeleteCoreAsync(id, ct), ct);

    private async Task DeleteCoreAsync(Guid id, CancellationToken ct)
    {
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _repository.DeleteAsync(id, ct).ConfigureAwait(false);
            _now = new Snapshot([.. _now.All.Where(v => v.Id != id)]);
        }
        finally
        {
            _writing.Release();
        }

        Changed?.Invoke();
    }

    private sealed class Snapshot
    {
        public static readonly Snapshot Empty = new([]);

        private readonly FrozenDictionary<Guid, FrozenDictionary<string, PadVariable>> _byScope;

        public Snapshot(IReadOnlyList<PadVariable> all)
        {
            All = all;
            QuickWords = [.. all.Where(v => v is { IsQuickWord: true, IsSecret: false, Stored.Length: > 0 })];
            // The database only knows upper and lower case of Latin letters, so a name could in theory be there twice.
            _byScope = all.GroupBy(v => v.BoardId ?? Guid.Empty).ToFrozenDictionary(
                g => g.Key,
                g => g.DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToFrozenDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase));
        }

        public IReadOnlyList<PadVariable> All { get; }

        public PadVariable[] QuickWords { get; }

        public PadVariable? Find(string name, Guid? boardId) =>
            _byScope.TryGetValue(boardId ?? Guid.Empty, out FrozenDictionary<string, PadVariable>? scope) && scope.TryGetValue(name, out PadVariable? found)
                ? found
                : null;
    }
}
