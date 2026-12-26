namespace Maswadda.Application.Ports;

/// <summary>Provides current timestamps for deterministic testing.</summary>
public interface IDateTimeProvider
{
    DateTimeOffset UtcNow { get; }
}

/// <summary>Manages locally persisted media blobs inside Maswadda's board vault.</summary>
public interface IVaultStorageService
{
    Task<string> SaveBytesAsync(Guid boardId, string fileExtension, byte[] content, CancellationToken ct = default);
    Task<string> CopyFileToVaultAsync(Guid boardId, string sourceFilePath, CancellationToken ct = default);
    string AllocateVaultFilePath(Guid boardId, string fileExtension, out string relativePath);
    string ResolveAbsolutePath(string storedPath);
    Task DeleteManagedFileAsync(string relativePath, CancellationToken ct = default);
    Task DeleteBoardVaultAsync(Guid boardId, CancellationToken ct = default);
    bool FileExists(string storedPath);
    long? GetFileSize(string storedPath);
}

/// <summary>Clipboard payload kind detected during Ctrl+V paste.</summary>
public enum ClipboardPayloadKind
{
    Empty = 0,
    Text = 1,
    ImagePng = 2,
    Files = 3
}

/// <summary>Normalized clipboard snapshot.</summary>
/// <param name="IsSensitive">The program it was copied from asked that it is not kept (a password manager, a Secret card).</param>
public sealed record ClipboardPayload(
    ClipboardPayloadKind Kind,
    string? Text = null,
    byte[]? ImagePngBytes = null,
    IReadOnlyList<string>? FilePaths = null,
    int? ImageWidth = null,
    int? ImageHeight = null,
    bool IsSensitive = false);

/// <summary>Clipboard abstraction for pasting text, screenshots, or files.</summary>
public interface IClipboardPort
{
    // Another program can hold the clipboard for seconds, so nothing here is waited for on the caller's thread: reading is
    // asynchronous, and the Set methods return at once and work in the order they were called.
    Task<ClipboardPayload> InspectClipboardAsync();
    void SetText(string text);
    void SetImageFromFile(string imagePath);

    /// <summary>Puts <paramref name="text"/> there for other programs (it may be empty), and the ids of the cards for Maswadda.</summary>
    void SetCards(ClipboardCards cards, string text);

    /// <summary>The cards of the last <see cref="SetCards"/>, or null when something else was copied since.</summary>
    Task<ClipboardCards?> GetCardsAsync();
}

/// <summary>Microphone capture port for voice notes.</summary>
public interface IAudioRecorderPort
{
    bool IsRecording { get; }
    Task StartRecordingAsync(string outputWavPath, CancellationToken ct = default);
    Task<long> StopRecordingAsync(CancellationToken ct = default);
}

/// <summary>OS shell integration for opening files in default apps or revealing them in Explorer.</summary>
public interface IShellLauncherPort
{
    bool OpenInDefaultApp(string pathOrUrl);
    bool RevealInExplorer(string filePath);
}

/// <summary>The same for the window: Windows takes long to open something on a drive that is slow or gone.</summary>
public static class ShellLauncherPortExtensions
{
    public static Task<bool> OpenInDefaultAppAsync(this IShellLauncherPort shell, string pathOrUrl) =>
        Task.Run(() => shell.OpenInDefaultApp(pathOrUrl));

    public static Task<bool> RevealInExplorerAsync(this IShellLauncherPort shell, string filePath) =>
        Task.Run(() => shell.RevealInExplorer(filePath));
}
