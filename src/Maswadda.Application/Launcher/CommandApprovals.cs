using Maswadda.Application.Ports;

namespace Maswadda.Application.Launcher;

/// <summary>
/// The commands that the user of this computer wrote or allowed, as marks and never as text. They are kept beside the pads and
/// not in them, so nothing that arrives with a pad, a file or an agent can bring its own permission.
/// </summary>
public sealed class CommandApprovals(IUiStateStore store)
{
    public const string Key = "command-card-approvals";

    /// <summary>The oldest is forgotten first, and then asked about again.</summary>
    public const int Max = 1_000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<string>? _marks;

    public async Task<bool> HasAsync(string mark, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return (await LoadAsync(ct).ConfigureAwait(false)).Contains(mark);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AddAsync(string mark, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            List<string> marks = await LoadAsync(ct).ConfigureAwait(false);
            if (marks.Contains(mark))
            {
                return;
            }

            marks.Add(mark);
            marks.RemoveRange(0, Math.Max(0, marks.Count - Max));
            await store.SaveAsync(Key, marks, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<string>> LoadAsync(CancellationToken ct) => _marks ??= await store.LoadAsync<List<string>>(Key, ct).ConfigureAwait(false) ?? [];
}
