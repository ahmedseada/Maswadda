using System.Text.Json;
using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Configuration;

namespace Maswadda.Infrastructure.Deploy;

/// <summary><c>Deploy/&lt;card&gt;/variables.json</c> in the data folder. It goes with the card's files when the card is gone.</summary>
public sealed class VariableStore(MaswaddaStorageOptions options) : IVariableStore, IDisposable
{
    public const string FileName = "variables.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>The place of the file from the data folder.</summary>
    public static string PlaceOf(Guid card) => Path.Combine("Deploy", card.ToString("N"), FileName);

    public static byte[] Write(DeployVariables variables) => JsonSerializer.SerializeToUtf8Bytes(variables, Json);

    public async Task<DeployVariables> ReadAsync(Guid card, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Read(card), ct).ConfigureAwait(false);
        }
        finally
        {
            _one.Release();
        }
    }

    public async Task<DeployVariables> ChangeAsync(Guid card, Func<DeployVariables, DeployVariables> change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                DeployVariables now = change(Read(card));
                string file = Path.Combine(options.DataDirectory, PlaceOf(card)), next = file + ".new";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllBytes(next, Write(now));
                    File.Move(next, file, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new DeployException($"The variables could not be kept: {ex.Message}", ex);
                }

                return now;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _one.Release();
        }
    }

    public Task<IReadOnlyList<Guid>> CardsAsync(DateTime before, CancellationToken ct = default) => Task.Run<IReadOnlyList<Guid>>(() =>
    {
        string root = Path.Combine(options.DataDirectory, "Deploy");
        return !Directory.Exists(root) ? [] :
        [
            .. Directory.EnumerateDirectories(root).Where(f => File.Exists(Path.Combine(f, FileName)) && File.GetLastWriteTimeUtc(Path.Combine(f, FileName)) < before)
                .Select(f => Guid.TryParseExact(Path.GetFileName(f), "N", out Guid card) ? card : Guid.Empty).Where(c => c != Guid.Empty)
        ];
    }, ct);

    public bool Has(Guid card) => File.Exists(Path.Combine(options.DataDirectory, PlaceOf(card)));

    public async Task DeleteAsync(Guid card, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string file = Path.Combine(options.DataDirectory, PlaceOf(card)), folder = Path.GetDirectoryName(file)!;
            if (Directory.Exists(folder))
            {
                File.Delete(file);
                File.Delete(file + ".new");
                if (!Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
        }
        finally
        {
            _one.Release();
        }
    }

    public void Dispose() => _one.Dispose();

    private DeployVariables Read(Guid card)
    {
        string file = Path.Combine(options.DataDirectory, PlaceOf(card));
        try
        {
            return File.Exists(file) ? Clean(JsonSerializer.Deserialize<DeployVariables>(File.ReadAllBytes(file), Json)) : DeployVariables.Nothing;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Without the cause: its text can hold a part of the file.
            throw new DeployException("The variables of this card can't be read.");
        }
    }

    /// <summary>The file came perhaps from another computer: what is missing in it becomes empty.</summary>
    private static DeployVariables Clean(DeployVariables? all) => all is null ? DeployVariables.Nothing : all with
    {
        Card = Whole(all.Card),
        Projects = Whole(all.Projects),
        Asked = (all.Asked ?? new Dictionary<Guid, IReadOnlyList<string>>()).Where(a => a.Value is not null).ToDictionary(),
        Suggested = [.. (all.Suggested ?? []).Where(s => s is { Name: not null, Where: not null } && VariableRules.ProblemOfName(s.Name) is null)],
        SameAs = all.SameAs ?? new Dictionary<Guid, Guid>(),
        SetFor = Enum.IsDefined(all.SetFor) ? all.SetFor : VariableTarget.Apps
    };

    private static Dictionary<T, IReadOnlyList<StoredVariable>> Whole<T>(IReadOnlyDictionary<T, IReadOnlyList<StoredVariable>>? all)
        where T : notnull =>
        (all ?? new Dictionary<T, IReadOnlyList<StoredVariable>>()).Where(v => v.Value is not null).ToDictionary(v => v.Key, v => (IReadOnlyList<StoredVariable>)[.. v.Value.Where(o => o?.Name is not null && VariableRules.ProblemOfName(o.Name) is null)]);
}
