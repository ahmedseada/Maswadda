using System.IO;
using Maswadda.App.Elements;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.ViewModels;

/// <summary>
/// Board helpers used by element content actions (agent C2): cards derived from another card's file (audio Enhance,
/// Trim silence, a spectrogram range cut). The source card is never changed: the result is a new card placed to its
/// right and linked to it, so the user can compare both and delete either.
/// </summary>
public sealed partial class BoardViewModel
{
    private readonly ElementTools? _elementTools;

    /// <summary>The model-free element tools handed to every element (null when the app runs without them).</summary>
    public ElementTools? ElementTools => _elementTools;

    /// <summary>
    /// Adds a vault-managed card for a file that was written next to <paramref name="source"/>'s file (relative vault
    /// path), places it to the right of the source, links the two with <paramref name="linkLabel"/> and selects it.
    /// </summary>
    public async Task<CanvasItemViewModel?> AddDerivedFileCardAsync(
        CanvasItemViewModel source,
        CanvasItemType type,
        string vaultRelativePath,
        string title,
        string linkLabel,
        long? durationMs = null,
        string? mimeType = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ActiveBoard is null || ActiveBoard.Id != source.BoardId)
        {
            return null;
        }

        string absolutePath = _vault.ResolveAbsolutePath(vaultRelativePath);
        Guid boardId = ActiveBoard.Id;
        long size = await Task.Run(() => new FileInfo(absolutePath) is { Exists: true } file ? file.Length : 0);
        if (ActiveBoard?.Id != boardId)
        {
            return null;
        }

        (double w, double h) = FileTypeClassifier.GetDefaultSize(type);
        System.Windows.Point at = FreeSpotBeside(source, type, gap: 40);

        CanvasItem card = CanvasItem.Create(
            ActiveBoard.Id,
            type,
            title,
            CanvasRect.Create(at.X, at.Y, w, h),
            StorageMode.VaultManaged,
            _clock.UtcNow,
            filePath: vaultRelativePath,
            originalFileName: Path.GetFileName(vaultRelativePath),
            mimeType: mimeType,
            fileSizeBytes: size,
            durationMs: durationMs,
            zIndex: GetNextZIndex());

        CanvasItemViewModel vm = await RunAsOneStepAsync($"Add “{title}”", async () =>
        {
            await _selectionService.SaveMovedItemsAsync([card]);
            CanvasItemViewModel added = AddItemViewModel(card);
            await AddConnectionAsync(source, added, linkLabel, ConnectionStyle.Curved);
            return added;
        });
        SelectItem(vm, additive: false);
        return vm;
    }
}
