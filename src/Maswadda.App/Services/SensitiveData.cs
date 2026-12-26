using System.IO;
using System.Windows;

namespace Maswadda.App.Services;

/// <summary>The marks with which password managers and browsers ask that something copied is not kept.</summary>
public static class SensitiveData
{
    public const string ExcludeFromMonitors = "ExcludeClipboardContentFromMonitorProcessing";
    public const string InHistory = "CanIncludeInClipboardHistory";
    public const string InCloud = "CanUploadToCloudClipboard";

    /// <summary>An older mark with the same meaning.</summary>
    private const string IgnoreByViewers = "Clipboard Viewer Ignore";

    public static bool IsMarked(IDataObject? data) =>
        data is not null && (data.GetDataPresent(ExcludeFromMonitors) || data.GetDataPresent(IgnoreByViewers) || (data.GetDataPresent(InHistory) && IsZero(data.GetData(InHistory))));

    private static bool IsZero(object? value) => value is MemoryStream { Length: > 0 } stream && stream.ToArray().Take(4).All(b => b == 0);
}
