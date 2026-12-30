using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CardGraph;

/// <summary>Repository-backed <see cref="ICardGraphRewriter"/>; every operation becomes one <see cref="CanvasChangeSet"/>.</summary>
public sealed class CardGraphRewriter : ICardGraphRewriter
{
    /// <summary>The note of a copy that left secrets out.</summary>
    public const string SecretsStay = "Secret cards are moved, never copied.";

    private const double TransferGap = 80.0;

    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;
    private readonly IVaultStorageService _vault;
    private readonly IDateTimeProvider _clock;
    private readonly ICanvasChangeHistory _history;
    private readonly ICardPlainTextProvider _plainText;

    public CardGraphRewriter(
        ICanvasItemRepository items,
        IConnectionRepository connections,
        IVaultStorageService vault,
        IDateTimeProvider clock,
        ICanvasChangeHistory history,
        ICardPlainTextProvider plainText)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _plainText = plainText ?? throw new ArgumentNullException(nameof(plainText));
    }

    public Task<CardGraphResult> MergeAsync(CardMergeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return InTurnAsync(pad => MergeCoreAsync(request, pad, ct), ct);
    }

    private async Task<CardGraphResult> MergeCoreAsync(CardMergeRequest request, Guid? pad, CancellationToken ct)
    {
        CanvasItem survivor = await RequireAsync(request.SurvivorId, ct).ConfigureAwait(false);
        var others = new List<CanvasItem>();
        foreach (Guid id in request.MergedIds.Distinct().Where(id => id != survivor.Id))
        {
            others.Add(await RequireAsync(id, ct).ConfigureAwait(false));
        }

        string? refusal = CardMergeRules.CheckMergeable(survivor, others);
        if (refusal is not null)
        {
            throw new CardGraphException(refusal);
        }

        DateTimeOffset now = _clock.UtcNow;
        CanvasItem merged = request.MergedState ?? CardMergeRules.Merge(survivor, others, _plainText.GetPlainText, now);
        if (merged.Id != survivor.Id || merged.BoardId != survivor.BoardId)
        {
            throw new CardGraphException("The merged card must keep the survivor's id and pad.");
        }

        // Reactions of every merged card are unioned onto the survivor (its other metadata, e.g. frameless, is kept).
        if (request.MergedState is null)
        {
            merged.SetMetadata(CardMergeRules.MergeReactionsJson([survivor.Metadata, .. others.Select(o => o.Metadata)]), now);
        }

        var upserts = new List<CanvasItem> { merged };
        var deletes = new List<Guid>();
        var add = new List<CanvasConnection>();
        var remove = new List<CanvasConnection>();
        var created = new List<Guid>();
        var notes = new List<string>();

        List<CanvasItem> local = others.Where(o => o.BoardId == survivor.BoardId).ToList();
        if (local.Count > 0)
        {
            IReadOnlyList<CanvasConnection> lines = await _connections.GetByBoardIdAsync(survivor.BoardId, ct).ConfigureAwait(false);
            RepointPlan plan = ConnectionRepointer.Plan(lines, local.ToDictionary(o => o.Id, _ => survivor.Id), now);
            deletes.AddRange(local.Select(o => o.Id));
            add.AddRange(plan.Added);
            remove.AddRange(plan.Removed);
        }

        foreach (CanvasItem remote in others.Where(o => o.BoardId != survivor.BoardId))
        {
            IReadOnlyList<CanvasConnection> lines = await _connections.GetByBoardIdAsync(remote.BoardId, ct).ConfigureAwait(false);
            int lineCount = lines.Count(c => c.SourceItemId == remote.Id || c.TargetItemId == remote.Id);
            deletes.Add(remote.Id);
            if (lineCount == 0)
            {
                continue;
            }

            CanvasItem portal = CanvasItem.Create(
                remote.BoardId,
                CanvasItemType.BoardPortal,
                $"Merged into “{merged.Title}”",
                remote.Bounds,
                StorageMode.Inline,
                now,
                textContent: survivor.BoardId.ToString("D"),
                zIndex: remote.ZIndex,
                borderColor: "#8B5CF6");
            RepointPlan plan = ConnectionRepointer.Plan(lines, new Dictionary<Guid, Guid> { [remote.Id] = portal.Id }, now);
            upserts.Add(portal);
            created.Add(portal.Id);
            add.AddRange(plan.Added);
            remove.AddRange(plan.Removed);
            notes.Add($"“{remote.Title}” was on another pad: a portal to the merged card's pad took its place and keeps its {lineCount} line(s).");
        }

        string description = request.Description ?? $"Merge {others.Count + 1} cards into “{merged.Title}”";
        CanvasChangeSet change = await CommitAsync(new CardGraphEdit(description, upserts, deletes, add, remove), pad, ct).ConfigureAwait(false);
        return new CardGraphResult(change, survivor.Id, created, notes);
    }

    public Task<CardGraphResult> SplitAsync(CardSplitRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return InTurnAsync(pad => SplitCoreAsync(request, pad, ct), ct);
    }

    private async Task<CardGraphResult> SplitCoreAsync(CardSplitRequest request, Guid? pad, CancellationToken ct)
    {
        if (request.Parts.Count == 0)
        {
            throw new CardGraphException("A split needs at least one part.");
        }

        CanvasItem source = await RequireAsync(request.SourceId, ct).ConfigureAwait(false);
        if (request.Parts.Any(p => p.BoardId != source.BoardId || p.Id == source.Id)
            || request.Parts.Select(p => p.Id).Distinct().Count() != request.Parts.Count)
        {
            throw new CardGraphException("Split parts must be new cards on the same pad as the source.");
        }

        DateTimeOffset now = _clock.UtcNow;
        var add = new List<CanvasConnection>();
        var remove = new List<CanvasConnection>();
        var deletes = new List<Guid>();
        if (request.KeepSource)
        {
            if (request.ConnectSourceToParts)
            {
                add.AddRange(request.Parts.Select(p => CanvasConnection.Create(source.BoardId, source.Id, p.Id, now)));
            }
        }
        else
        {
            IReadOnlyList<Guid> heirs = request.EdgePolicy switch
            {
                SplitEdgePolicy.FirstPart => [request.Parts[0].Id],
                SplitEdgePolicy.AllParts => [.. request.Parts.Select(p => p.Id)],
                _ => []
            };
            IReadOnlyList<CanvasConnection> lines = await _connections.GetByBoardIdAsync(source.BoardId, ct).ConfigureAwait(false);
            RepointPlan plan = ConnectionRepointer.Plan(lines, new Dictionary<Guid, IReadOnlyList<Guid>> { [source.Id] = heirs }, now);
            add.AddRange(plan.Added);
            remove.AddRange(plan.Removed);
            deletes.Add(source.Id);
        }

        string description = request.Description ?? $"Split “{source.Title}” into {request.Parts.Count} cards";
        CanvasChangeSet change = await CommitAsync(new CardGraphEdit(description, request.Parts, deletes, add, remove), pad, ct).ConfigureAwait(false);
        return new CardGraphResult(change, request.Parts[0].Id, [.. request.Parts.Select(p => p.Id)], []);
    }

    public Task<CardGraphResult> ReplaceAsync(CanvasItem replacement, string description, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return InTurnAsync(pad => ReplaceCoreAsync(replacement, description, pad, ct), ct);
    }

    private async Task<CardGraphResult> ReplaceCoreAsync(CanvasItem replacement, string description, Guid? pad, CancellationToken ct)
    {
        CanvasItem existing = await RequireAsync(replacement.Id, ct).ConfigureAwait(false);
        if (existing.BoardId != replacement.BoardId)
        {
            throw new CardGraphException("Use a transfer to move a card to another pad.");
        }

        CanvasChangeSet change = await CommitAsync(CardGraphEdit.Of(description, [replacement]), pad, ct).ConfigureAwait(false);
        return new CardGraphResult(change, replacement.Id, [], []);
    }

    public Task<CardGraphResult> TransferAsync(CardTransferRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return InTurnAsync(pad => TransferOneAsync(request, pad, ct), ct);
    }

    private async Task<CardGraphResult> TransferOneAsync(CardTransferRequest request, Guid? pad, CancellationToken ct)
    {
        TransferPlan plan = await PlanTransferAsync(request, ct).ConfigureAwait(false);
        string verb = request.Copy ? "Copy" : "Move";
        string description = request.Description ?? (plan.Sources.Count == 1
            ? $"{verb} “{plan.Sources[0].Title}” to another pad"
            : $"{verb} {plan.Sources.Count} cards to another pad");
        return await TransferAsync([plan], description, pad, ct).ConfigureAwait(false);
    }

    public Task<CardGraphResult> TransferManyAsync(IReadOnlyList<CardTransferRequest> requests, string description, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return InTurnAsync(pad => TransferManyCoreAsync(requests, description, pad, ct), ct);
    }

    private async Task<CardGraphResult> TransferManyCoreAsync(IReadOnlyList<CardTransferRequest> requests, string description, Guid? pad, CancellationToken ct)
    {
        if (requests.Count == 0)
        {
            throw new CardGraphException("No card was chosen.");
        }

        var plans = new List<TransferPlan>();
        foreach (CardTransferRequest request in requests)
        {
            plans.Add(await PlanTransferAsync(request, ct).ConfigureAwait(false));
        }

        return await TransferAsync(plans, description, pad, ct).ConfigureAwait(false);
    }

    /// <summary>What one transfer writes. <paramref name="DroppedLines"/> are the lines to cards that do not come along.</summary>
    private sealed record TransferPlan(
        CardTransferRequest Request,
        IReadOnlyList<CanvasItem> Sources,
        IReadOnlyList<CanvasItem> Upserts,
        IReadOnlyList<CanvasConnection> Lines,
        IReadOnlyList<Guid> DroppedLines,
        IReadOnlyList<string> Notes);

    private async Task<CardGraphResult> TransferAsync(IReadOnlyList<TransferPlan> plans, string description, Guid? pad, CancellationToken ct)
    {
        List<CanvasItem> upserts = [.. plans.SelectMany(p => p.Upserts)];
        List<string> notes = [.. plans.SelectMany(p => p.Notes)];
        int dropped = plans.SelectMany(p => p.DroppedLines).Distinct().Count();
        if (dropped > 0)
        {
            notes.Add($"{dropped} line(s) to cards that stayed behind were removed (Undo restores them).");
        }

        CanvasChangeSet change = await CommitAsync(new CardGraphEdit(description, upserts, [], [.. plans.SelectMany(p => p.Lines)], []), pad, ct).ConfigureAwait(false);
        return new CardGraphResult(change, upserts[0].Id, [.. plans.Where(p => p.Request.Copy).SelectMany(p => p.Upserts).Select(u => u.Id)], notes);
    }

    private async Task<TransferPlan> PlanTransferAsync(CardTransferRequest request, CancellationToken ct)
    {
        var sources = new List<CanvasItem>();
        foreach (Guid id in request.ItemIds.Distinct())
        {
            CanvasItem item = await RequireAsync(id, ct).ConfigureAwait(false);
            if (item.ItemType == CanvasItemType.Secret && request.Copy)
            {
                throw new CardGraphException(SecretsStay);
            }

            if (request.Copy || item.BoardId != request.TargetBoardId)
            {
                sources.Add(item);
            }
        }

        if (sources.Count == 0)
        {
            throw new CardGraphException("The card is already on that pad.");
        }

        var notes = new List<string>();
        foreach (Guid pad in sources.Where(s => s.ItemType == CanvasItemType.Panel).Select(s => s.BoardId).Distinct().ToList())
        {
            // A panel takes its cards along.
            IReadOnlyList<CanvasItem> all = PanelRules.WithTheirCards(sources, await _items.GetByBoardIdAsync(pad, ct).ConfigureAwait(false));
            sources = [.. all.Where(i => i.ItemType != CanvasItemType.Secret || !request.Copy)];
            if (sources.Count < all.Count)
            {
                notes.Add(SecretsStay);
            }
        }

        DateTimeOffset now = _clock.UtcNow;
        IReadOnlyList<CanvasItem> targetItems = await _items.GetByBoardIdAsync(request.TargetBoardId, ct).ConfigureAwait(false);
        (double originX, double originY) = request.TargetTopLeft ?? (targetItems.Count == 0
            ? (120.0, 120.0)
            : (targetItems.Max(i => i.Bounds.Right) + TransferGap, targetItems.Min(i => i.Bounds.Y)));
        double minX = sources.Min(i => i.Bounds.X);
        double minY = sources.Min(i => i.Bounds.Y);
        int z = targetItems.Count == 0 ? 1 : targetItems.Max(i => i.ZIndex) + 1;

        Dictionary<Guid, Guid> idMap = sources.ToDictionary(i => i.Id, i => request.Copy ? Guid.NewGuid() : i.Id);
        var upserts = new List<CanvasItem>();
        foreach (CanvasItem item in sources.OrderBy(i => i.ZIndex))
        {
            string? filePath = await CopyVaultFileAsync(item, request.TargetBoardId, notes, ct).ConfigureAwait(false);
            CanvasItem moved = CanvasItemCopy.With(
                item,
                id: idMap[item.Id],
                boardId: request.TargetBoardId,
                bounds: CanvasRect.Create(originX + (item.Bounds.X - minX), originY + (item.Bounds.Y - minY), item.Bounds.Width, item.Bounds.Height),
                filePath: filePath,
                updatedAt: now);
            moved.SetZIndex(z++, now);
            if (PanelRules.PanelOf(moved) is { } panel && !idMap.ContainsKey(panel))
            {
                PanelRules.Put(moved, null, now); // its panel stays behind
            }

            await BringShelfPicturesAsync(moved, notes, now, ct).ConfigureAwait(false);
            if (request.Copy)
            {
                PointAtCopies(moved, idMap, now);
                if (moved.ItemType == CanvasItemType.Environment)
                {
                    moved.UpdateText(EnvironmentElementCore.TextOfCopy(moved.TextContent), now);
                }
                else if (moved.ItemType == CanvasItemType.Deploy)
                {
                    moved.UpdateText(DeployElementCore.TextOfCopy(item.Id, moved.TextContent), now);
                }
            }

            upserts.Add(moved);
        }

        var add = new List<CanvasConnection>();
        var dropped = new List<Guid>();
        foreach (Guid boardId in sources.Select(s => s.BoardId).Distinct())
        {
            IReadOnlyList<CanvasConnection> lines = await _connections.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
            foreach (CanvasConnection line in lines)
            {
                bool hasSource = idMap.TryGetValue(line.SourceItemId, out Guid newSource);
                bool hasTarget = idMap.TryGetValue(line.TargetItemId, out Guid newTarget);
                if (hasSource && hasTarget)
                {
                    add.Add(request.Copy
                        ? CanvasConnection.Create(request.TargetBoardId, newSource, newTarget, now, line.Label, line.Style)
                        : CanvasConnection.Rehydrate(line.Id, request.TargetBoardId, newSource, newTarget, line.Label, line.Style, line.CreatedAt));
                }
                else if (!request.Copy && (hasSource || hasTarget))
                {
                    dropped.Add(line.Id);
                }
            }
        }

        return new TransferPlan(request, sources, upserts, add, dropped, notes);
    }

    /// <summary>
    /// Cards that name other cards by id (a template its output) name the copies when both were
    /// copied, so the copy never acts on the originals' group.
    /// </summary>
    private static void PointAtCopies(CanvasItem copy, IReadOnlyDictionary<Guid, Guid> copyOf, DateTimeOffset now)
    {
        if (copy.ItemType == CanvasItemType.Chat)
        {
            ChatElementCore chat = ChatElementCore.Load(copy.TextContent);
            if (chat.PointAtCopies(copyOf))
            {
                copy.UpdateText(chat.Save(), now);
            }
        }

        if (copy.Metadata is { } metadata)
        {
            copy.SetMetadata(copyOf.Aggregate(metadata, (text, pair) => text.Replace(pair.Key.ToString("D"), pair.Value.ToString("D"), StringComparison.OrdinalIgnoreCase)), now);
        }
    }

    public Task<CardGraphResult> ApplyAsync(CardGraphEdit edit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        CardGraphEdit now = edit with { Upserts = [.. edit.Upserts.Select(CanvasItemCopy.Clone)] }; // the cards go on changing while this waits
        return InTurnAsync(pad => ApplyCoreAsync(now, pad, ct), ct);
    }

    public Task<CanvasChangeSet> PlanAsync(CardGraphEdit edit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return BuildChangeAsync(edit with { Upserts = [.. edit.Upserts.Select(CanvasItemCopy.Clone)] }, ct);
    }

    private async Task<CardGraphResult> ApplyCoreAsync(CardGraphEdit edit, Guid? pad, CancellationToken ct)
    {
        CanvasChangeSet change = await CommitAsync(edit, pad, ct).ConfigureAwait(false);
        HashSet<Guid> existed = change.ItemsBefore.Select(i => i.Id).ToHashSet();
        List<Guid> created = change.ItemsAfter.Where(i => !existed.Contains(i.Id)).Select(i => i.Id).ToList();
        return new CardGraphResult(change, edit.Upserts.FirstOrDefault()?.Id, created, []);
    }

    // The step belongs to the pad that was open when it was asked for: the user can be on another one when it is written.
    private Task<CardGraphResult> InTurnAsync(Func<Guid?, Task<CardGraphResult>> work, CancellationToken ct)
    {
        Guid? pad = _history.ActivePadId;
        return CardWrites.OneByOneAsync(_items, () => work(pad), ct);
    }

    /// <summary>Snapshots the "before" state of everything the edit touches, writes it, and records one undo step.</summary>
    private async Task<CanvasChangeSet> CommitAsync(CardGraphEdit edit, Guid? pad, CancellationToken ct)
    {
        CanvasChangeSet change = await BuildChangeAsync(edit, ct).ConfigureAwait(false);
        await CanvasChangeApplier.ApplyAsync(change, _items, _connections, ct).ConfigureAwait(false);

        // A panel can put a dropped card back where it was. The caller has to show that, but there is nothing to undo.
        Dictionary<Guid, CanvasItem> before = change.ItemsBefore.ToDictionary(i => i.Id);
        CanvasChangeSet step = change.ItemsAfter.Any(i => before.TryGetValue(i.Id, out CanvasItem? old) && CanvasItemCopy.SameState(old, i))
            ? CanvasChangeSet.Between(change.Description, change.ItemsBefore, change.ItemsAfter, change.ConnectionsBefore, change.ConnectionsAfter)
            : change;
        if (ReferenceEquals(step, change) || !step.IsEmpty)
        {
            _history.Record(step, pad);
        }

        return change;
    }

    private async Task<CanvasChangeSet> BuildChangeAsync(CardGraphEdit edit, CancellationToken ct)
    {
        var before = new Dictionary<Guid, CanvasItem>();
        foreach (Guid id in edit.Upserts.Select(u => u.Id).Concat(edit.DeleteItemIds).Distinct())
        {
            CanvasItem? existing = await _items.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                before[id] = CanvasItemCopy.Clone(existing);
            }
        }

        HashSet<Guid> deleted = edit.DeleteItemIds.Where(before.ContainsKey).ToHashSet();
        List<CanvasItem> after = edit.Upserts
            .Where(u => !deleted.Contains(u.Id))
            .Where(u => !before.TryGetValue(u.Id, out CanvasItem? old) || !CanvasItemCopy.SameState(old, u))
            .Select(CanvasItemCopy.Clone)
            .ToList();

        // Cards that disappear from a pad (deleted, or moved to another pad) lose their lines there: snapshot them.
        HashSet<Guid> leaving = [.. deleted, .. after.Where(a => before.TryGetValue(a.Id, out CanvasItem? old) && old.BoardId != a.BoardId).Select(a => a.Id)];
        var linesBefore = new Dictionary<Guid, CanvasConnection>();
        foreach (Guid boardId in leaving.Select(id => before[id].BoardId).Distinct())
        {
            foreach (CanvasConnection line in await _connections.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false))
            {
                if (leaving.Contains(line.SourceItemId) || leaving.Contains(line.TargetItemId))
                {
                    linesBefore[line.Id] = CanvasItemCopy.Clone(line);
                }
            }
        }

        foreach (CanvasConnection line in edit.RemoveConnections)
        {
            linesBefore[line.Id] = CanvasItemCopy.Clone(line);
        }

        HashSet<Guid> afterIds = after.Select(a => a.Id).ToHashSet();
        List<CanvasItem> itemsBefore = before.Values.Where(b => deleted.Contains(b.Id) || afterIds.Contains(b.Id)).ToList();
        var change = new CanvasChangeSet(
            edit.Description,
            itemsBefore,
            after,
            [.. linesBefore.Values],
            [.. edit.AddConnections.Select(CanvasItemCopy.Clone)]);
        return await PanelRules.FollowAsync(_items, change, edit.ArePanelsDecided, _clock.UtcNow, ct).ConfigureAwait(false);
    }

    private async Task<CanvasItem> RequireAsync(Guid id, CancellationToken ct) =>
        await _items.GetByIdAsync(id, ct).ConfigureAwait(false)
        ?? throw new CardGraphException("That card no longer exists (it may have been deleted).");

    /// <summary>The pictures of a clipboard shelf are named in its text; the vault of a pad goes when the pad is deleted, so each pad has its own.</summary>
    private async Task BringShelfPicturesAsync(CanvasItem moved, List<string> notes, DateTimeOffset now, CancellationToken ct)
    {
        if (moved.ItemType != CanvasItemType.ClipboardShelf)
        {
            return;
        }

        ClipboardShelfElementCore shelf = ClipboardShelfElementCore.Load(moved.TextContent);
        List<ShelfEntry> pictures = [.. shelf.Entries.Where(e => e.Kind == ShelfEntryKind.Picture)];
        int missing = 0;
        foreach (ShelfEntry picture in pictures)
        {
            if (_vault.FileExists(picture.File!))
            {
                picture.File = await _vault.CopyFileToVaultAsync(moved.BoardId, _vault.ResolveAbsolutePath(picture.File!), ct).ConfigureAwait(false);
            }
            else
            {
                missing++;
                shelf.Remove(picture.Id);
            }
        }

        if (missing > 0)
        {
            notes.Add($"{missing} picture(s) of “{moved.Title}” are missing from the vault, so they did not come along.");
        }

        if (pictures.Count > 0)
        {
            moved.UpdateText(shelf.Save(), now);
        }
    }

    /// <summary>
    /// Copies a vault-managed file into the target pad's vault, so deleting either pad never deletes the other's file.
    /// The original file stays where it was (undo still points at it).
    /// </summary>
    private async Task<string?> CopyVaultFileAsync(CanvasItem item, Guid targetBoardId, List<string> notes, CancellationToken ct)
    {
        if (item.StorageMode != StorageMode.VaultManaged || string.IsNullOrWhiteSpace(item.FilePath))
        {
            return null;
        }

        if (!_vault.FileExists(item.FilePath))
        {
            notes.Add($"The file of “{item.Title}” is missing from the vault, so it did not come along.");
            return null;
        }

        return await _vault.CopyFileToVaultAsync(targetBoardId, _vault.ResolveAbsolutePath(item.FilePath), ct).ConfigureAwait(false);
    }
}
