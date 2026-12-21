using Maswadda.Domain.Enums;

namespace Maswadda.Application.Models;

/// <summary>Preferred compute backend for future Phase 2 Idrak AI execution.</summary>
public enum IdrakComputeDevice
{
    Auto = 0,
    Cpu = 1,
    Cuda = 2,
    Vulkan = 3,
    Hip = 4
}

/// <summary>Comprehensive persisted user preferences covering UI, canvas, storage, media, and Idrak AI toggles.</summary>
public sealed record AppSettings
{
    // Appearance & Typography
    public bool IsDarkTheme { get; init; } = false;
    public bool DefaultRtlText { get; init; } = true;
    public double DefaultFontSize { get; init; } = 14.0;
    public bool ShowToastNotifications { get; init; } = true;
    public int ToastDurationSeconds { get; init; } = 5;

    // Spatial Canvas & Interaction
    public bool DefaultGridSnap { get; init; } = false;
    public double GridSize { get; init; } = 24.0;
    public double ZoomStep { get; init; } = 0.12;
    public bool ConfirmBeforeDelete { get; init; } = false;
    public bool OpenPreviewOnDoubleClick { get; init; } = true;

    // Storage & Capture
    public StorageMode DefaultDroppedFileStorage { get; init; } = StorageMode.ExternalLinked;
    public int MaxInlineTextPreviewKb { get; init; } = 256;
    public bool VerboseLogging { get; init; } = false;

    // Media & Audio
    public bool AutoPlayMediaInPreview { get; init; } = false;
    public int MaxVoiceNoteMinutes { get; init; } = 15;

    // AI & Idrak (Phase 2 Controls)
    public bool EnableAiFeatures { get; init; } = false;
    public bool EnableVoiceTranscription { get; init; } = true;
    public bool EnableImageAndPdfOcr { get; init; } = true;
    public bool EnableSmartSummariesAndRewrite { get; init; } = true;
    public bool EnableSemanticAutoConnect { get; init; } = true;
    public bool EnableLocalRagSearch { get; init; } = true;
    public IdrakComputeDevice PreferredIdrakDevice { get; init; } = IdrakComputeDevice.Auto;
    public string? IdrakModelsDirectory { get; init; }

    public static AppSettings Default { get; } = new();
}
