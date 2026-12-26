using Maswadda.App.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Sharing;

/// <summary>
/// What the board view of a shared pad gets instead of the app's own services: nothing is stored, opened or copied, and
/// messages go to the window of that pad only.
/// So a shared pad cannot reach the guest's database, search, tools, calendar or programs, whatever its cards ask for.
/// </summary>
internal sealed class GuestPorts(ISettingsService settings, Action<string> tell) :
    IBoardRepository, IShellLauncherPort, IClipboardPort, INotificationCenter, ISettingsService, IElementFilePicker, IServiceProvider
{
    /// <summary>For cards that ask the app itself: without an answer they would open a real file window.</summary>
    object? IServiceProvider.GetService(Type serviceType) => serviceType == typeof(IElementFilePicker) ? this : null;

    string? IElementFilePicker.PickSaveFile(string title, string filter, string suggestedFileName) => null;

    Task<IReadOnlyList<Board>> IBoardRepository.GetAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Board>>([]);

    Task<Board?> IBoardRepository.GetByIdAsync(Guid boardId, CancellationToken ct) => Task.FromResult<Board?>(null);

    Task IBoardRepository.SaveAsync(Board board, CancellationToken ct) => Task.CompletedTask;

    Task IBoardRepository.DeleteAsync(Guid boardId, CancellationToken ct) => Task.CompletedTask;

    public bool OpenInDefaultApp(string pathOrUrl) => false;

    public bool RevealInExplorer(string filePath) => false;

    public Task<ClipboardPayload> InspectClipboardAsync() => Task.FromResult(new ClipboardPayload(ClipboardPayloadKind.Empty));

    public void SetText(string text)
    {
    }

    public void SetImageFromFile(string imagePath)
    {
    }

    public void SetCards(ClipboardCards cards, string text)
    {
    }

    public Task<ClipboardCards?> GetCardsAsync() => Task.FromResult<ClipboardCards?>(null);

    public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null) =>
        tell($"{title}: {message}");

    public void ReportCrash(string context, Exception exception) => tell("That did not work.");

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
