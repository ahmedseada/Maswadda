using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Sharing;

/// <summary>
/// What the board view of a shared pad gets instead of the app's own services: nothing is stored, opened, copied or told.
/// So a shared pad cannot reach the guest's database, search, tools, calendar or programs, whatever its cards ask for.
/// </summary>
internal sealed class GuestPorts(ISettingsService settings) :
    IBoardRepository, ICanvasItemRepository, IConnectionRepository, IShellLauncherPort, IClipboardPort, INotificationCenter, ISettingsService
{
    Task<IReadOnlyList<Board>> IBoardRepository.GetAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Board>>([]);

    Task<Board?> IBoardRepository.GetByIdAsync(Guid boardId, CancellationToken ct) => Task.FromResult<Board?>(null);

    Task IBoardRepository.SaveAsync(Board board, CancellationToken ct) => Task.CompletedTask;

    Task IBoardRepository.DeleteAsync(Guid boardId, CancellationToken ct) => Task.CompletedTask;

    Task<IReadOnlyList<CanvasItem>> ICanvasItemRepository.GetByBoardIdAsync(Guid boardId, CancellationToken ct) => Task.FromResult<IReadOnlyList<CanvasItem>>([]);

    Task<CanvasItem?> ICanvasItemRepository.GetByIdAsync(Guid itemId, CancellationToken ct) => Task.FromResult<CanvasItem?>(null);

    Task ICanvasItemRepository.SaveAsync(CanvasItem item, CancellationToken ct) => Task.CompletedTask;

    Task ICanvasItemRepository.SaveBatchAsync(IReadOnlyList<CanvasItem> items, CancellationToken ct) => Task.CompletedTask;

    Task ICanvasItemRepository.DeleteBatchAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct) => Task.CompletedTask;

    Task<IReadOnlyList<SearchMatch>> ICanvasItemRepository.SearchAsync(string query, Guid? boardId, CancellationToken ct) => Task.FromResult<IReadOnlyList<SearchMatch>>([]);

    Task<IReadOnlyList<CanvasConnection>> IConnectionRepository.GetByBoardIdAsync(Guid boardId, CancellationToken ct) => Task.FromResult<IReadOnlyList<CanvasConnection>>([]);

    Task<CanvasConnection?> IConnectionRepository.GetByIdAsync(Guid connectionId, CancellationToken ct) => Task.FromResult<CanvasConnection?>(null);

    Task IConnectionRepository.SaveAsync(CanvasConnection connection, CancellationToken ct) => Task.CompletedTask;

    Task IConnectionRepository.DeleteAsync(Guid connectionId, CancellationToken ct) => Task.CompletedTask;

    Task IConnectionRepository.DeleteForItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct) => Task.CompletedTask;

    public bool OpenInDefaultApp(string pathOrUrl) => false;

    public bool RevealInExplorer(string filePath) => false;

    public ClipboardPayload InspectClipboard() => new(ClipboardPayloadKind.Empty);

    public void SetText(string text)
    {
    }

    public void SetImageFromFile(string imagePath)
    {
    }

    public void SetCards(ClipboardCards cards, string text)
    {
    }

    public ClipboardCards? GetCards() => null;

    public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
    {
    }

    public void ReportCrash(string context, Exception exception)
    {
    }

    public AppSettings Current => settings.Current;

    event Action<AppSettings>? ISettingsService.SettingsChanged
    {
        add { }
        remove { }
    }

    public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

    Task ISettingsService.SaveAsync(AppSettings changed, CancellationToken ct) => Task.CompletedTask;

    public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default) => Task.FromResult(Current);
}
