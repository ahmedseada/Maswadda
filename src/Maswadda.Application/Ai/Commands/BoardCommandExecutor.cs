namespace Maswadda.Application.Ai.Commands;

/// <summary>Outcome of running a previewed plan.</summary>
public sealed record BoardCommandRunResult(bool Succeeded, int AppliedCount, string Message, BoardCommandUndoEntry? Undo);

// WAVE2-MERGE: B1 owns Undo/Redo plumbing (Ctrl+Z). Push each BoardCommandUndoEntry onto B1's undo stack as ONE
// entry (Label + UndoAsync); until then Ask Maswadda offers its own "Undo" button and a Quick Open command.

/// <summary>
/// Undo of one Ask Maswadda run: every change of the run is reverted together, newest first, as a single step.
/// </summary>
public sealed class BoardCommandUndoEntry
{
    private readonly IBoardCommandSurface _surface;
    private readonly IReadOnlyList<Func<IBoardCommandSurface, CancellationToken, Task>> _undoActions;
    private int _state;

    internal BoardCommandUndoEntry(
        IBoardCommandSurface surface,
        Guid boardId,
        string label,
        int changeCount,
        IReadOnlyList<Func<IBoardCommandSurface, CancellationToken, Task>> undoActions)
    {
        _surface = surface;
        BoardId = boardId;
        Label = label;
        ChangeCount = changeCount;
        _undoActions = undoActions;
    }

    public Guid BoardId { get; }

    /// <summary>"Ask Maswadda: colour the selected cards red".</summary>
    public string Label { get; }

    public int ChangeCount { get; }

    public bool IsUndone => _state != 0;

    /// <summary>Reverts the whole run. Returns false if it was already undone or the pad is no longer open.</summary>
    public async Task<bool> UndoAsync(CancellationToken ct = default)
    {
        if (_surface.CaptureState()?.BoardId != BoardId)
        {
            return false;
        }

        if (Interlocked.Exchange(ref _state, 1) != 0)
        {
            return false;
        }

        for (int i = _undoActions.Count - 1; i >= 0; i--)
        {
            await _undoActions[i](_surface, ct);
        }

        return true;
    }
}

/// <summary>
/// Performs exactly the operations a <see cref="BoardCommandPreview"/> listed, journaling an inverse for each so the
/// whole run undoes as one step. If any operation fails, what was already applied is rolled back.
/// </summary>
/// <remarks>
/// Awaits keep the caller's context on purpose (no ConfigureAwait(false)): the surface is the UI's board, so every
/// call must stay on the thread that started the run.
/// </remarks>
public sealed class BoardCommandExecutor
{
    public async Task<BoardCommandRunResult> ExecuteAsync(
        BoardCommandPreview preview,
        IBoardCommandSurface surface,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(surface);

        if (!preview.CanRun)
        {
            return new BoardCommandRunResult(false, 0, preview.Problems.FirstOrDefault() ?? "Nothing to change.", null);
        }

        BoardCommandBoardState? state = surface.CaptureState();
        if (state is null || state.BoardId != preview.BoardId)
        {
            return new BoardCommandRunResult(false, 0, "The open pad changed since the preview. Ask again on this pad.", null);
        }

        var current = state.Items.ToDictionary(i => i.Id);
        var createdItems = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var createdFolders = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var journal = new List<Func<IBoardCommandSurface, CancellationToken, Task>>();
        int applied = 0;
        int skipped = 0;

        IReadOnlyList<BoardCommandOperation> operations = preview.Operations;
        try
        {
            int index = 0;
            while (index < operations.Count)
            {
                ct.ThrowIfCancellationRequested();

                // Consecutive card updates are saved in one batch.
                if (operations[index] is UpdateItemOperation)
                {
                    List<BoardCommandItemState> befores = [];
                    List<BoardCommandItemState> afters = [];
                    while (index < operations.Count && operations[index] is UpdateItemOperation update)
                    {
                        if (current.TryGetValue(update.Before.Id, out BoardCommandItemState? live))
                        {
                            BoardCommandItemState next = ApplyChange(live, update.Before, update.After);
                            befores.Add(live);
                            afters.Add(next);
                            current[live.Id] = next;
                        }
                        else
                        {
                            skipped++;
                        }

                        index++;
                    }

                    if (afters.Count > 0)
                    {
                        await surface.UpdateItemsAsync(Latest(afters), ct);
                        List<BoardCommandItemState> restore = Earliest(befores);
                        journal.Add((s, token) => s.UpdateItemsAsync(restore, token));
                        applied += afters.Count;
                    }

                    continue;
                }

                switch (operations[index])
                {
                    case CreateItemOperation create:
                    {
                        Guid id = await surface.CreateItemAsync(create.Type, create.Title, create.Text, create.X, create.Y, ct);
                        createdItems[create.Key] = id;
                        journal.Add((s, token) => s.DeleteCreatedItemsAsync([id], token));
                        applied++;
                        break;
                    }

                    case ConnectItemsOperation connect:
                    {
                        Guid? from = Resolve(connect.From, createdItems, current);
                        Guid? to = Resolve(connect.To, createdItems, current);
                        if (from is null || to is null)
                        {
                            skipped++;
                            break;
                        }

                        Guid connectionId = await surface.ConnectAsync(from.Value, to.Value, ct);
                        journal.Add((s, token) => s.DeleteConnectionAsync(connectionId, token));
                        applied++;
                        break;
                    }

                    case CreateFolderOperation folder:
                    {
                        Guid folderId = await surface.CreateFolderAsync(folder.Name, ct);
                        createdFolders[folder.Key] = folderId;
                        journal.Add((s, token) => s.DeleteFolderAsync(folderId, token));
                        applied++;
                        break;
                    }

                    case MovePadOperation move:
                    {
                        Guid? folderId = move.To.FolderId
                            ?? (move.To.CreatedKey is { } key && createdFolders.TryGetValue(key, out Guid created) ? created : null);
                        if (folderId is null)
                        {
                            skipped++;
                            break;
                        }

                        await surface.MovePadToFolderAsync(move.PadId, folderId, ct);
                        Guid? previous = move.FromFolderId;
                        journal.Add((s, token) => s.MovePadToFolderAsync(move.PadId, previous, token));
                        applied++;
                        break;
                    }
                }

                index++;
            }
        }
        catch (Exception ex)
        {
            await RollBackAsync(surface, journal);
            string reason = ex is OperationCanceledException ? "it was cancelled" : ex.Message;
            return new BoardCommandRunResult(false, 0, $"Nothing was changed: {reason}", null);
        }

        string label = $"Ask Maswadda: {preview.Plan.Request}";
        var undo = new BoardCommandUndoEntry(surface, preview.BoardId, label, applied, journal);
        string message = skipped == 0
            ? $"Applied {applied} change(s)."
            : $"Applied {applied} change(s); {skipped} skipped because the cards changed since the preview.";
        return new BoardCommandRunResult(applied > 0, applied, message, applied > 0 ? undo : null);
    }

    /// <summary>
    /// Applies only the fields an operation changes onto the live card: moves are deltas (so a card the user nudged
    /// after the preview still moves by the previewed amount); other fields take the new value.
    /// </summary>
    public static BoardCommandItemState ApplyChange(BoardCommandItemState live, BoardCommandItemState before, BoardCommandItemState after) =>
        live with
        {
            X = live.X + (after.X - before.X),
            Y = live.Y + (after.Y - before.Y),
            IsCollapsed = after.IsCollapsed != before.IsCollapsed ? after.IsCollapsed : live.IsCollapsed,
            IsTask = after.IsTask != before.IsTask ? after.IsTask : live.IsTask,
            IsTaskDone = after.IsTaskDone != before.IsTaskDone ? after.IsTaskDone : live.IsTaskDone,
            AccentColor = Changed(before.AccentColor, after.AccentColor) ? after.AccentColor : live.AccentColor,
            BackgroundColor = Changed(before.BackgroundColor, after.BackgroundColor) ? after.BackgroundColor : live.BackgroundColor,
            BorderColor = Changed(before.BorderColor, after.BorderColor) ? after.BorderColor : live.BorderColor,
            TextColor = Changed(before.TextColor, after.TextColor) ? after.TextColor : live.TextColor
        };

    private static bool Changed(string? before, string? after) => !string.Equals(before, after, StringComparison.OrdinalIgnoreCase);

    private static Guid? Resolve(BoardCommandItemRef reference, Dictionary<string, Guid> created, Dictionary<Guid, BoardCommandItemState> current)
    {
        if (reference.ItemId is { } id)
        {
            return current.ContainsKey(id) ? id : null;
        }

        return reference.CreatedKey is { } key && created.TryGetValue(key, out Guid createdId) ? createdId : null;
    }

    /// <summary>When a card changes twice in one batch, only its final state is saved.</summary>
    private static List<BoardCommandItemState> Latest(List<BoardCommandItemState> states) =>
        states.GroupBy(s => s.Id).Select(g => g.Last()).ToList();

    /// <summary>Undo restores each card's state from before its first change in the batch.</summary>
    private static List<BoardCommandItemState> Earliest(List<BoardCommandItemState> states) =>
        states.GroupBy(s => s.Id).Select(g => g.First()).ToList();

    private static async Task RollBackAsync(IBoardCommandSurface surface, List<Func<IBoardCommandSurface, CancellationToken, Task>> journal)
    {
        for (int i = journal.Count - 1; i >= 0; i--)
        {
            try
            {
                await journal[i](surface, CancellationToken.None);
            }
            catch (Exception)
            {
                // Best effort: keep reverting the rest.
            }
        }
    }
}
