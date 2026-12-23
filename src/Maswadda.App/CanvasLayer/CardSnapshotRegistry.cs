using System.Windows;
using System.Windows.Media;

namespace Maswadda.App.CanvasLayer;

/// <summary>A card region that renders its own export snapshot.</summary>
/// <param name="Host">The element whose on-canvas bounds the snapshot covers.</param>
/// <param name="CaptureAsync">Produces the snapshot image (null to fall back to the normal capture).</param>
public sealed record CardSnapshotSource(FrameworkElement Host, Func<CancellationToken, Task<ImageSource?>> CaptureAsync);

/// <summary>
/// Lets a card supply its own picture for the PNG export. The default capture (RenderTargetBitmap of the canvas) cannot
/// see content hosted in WebView2 (airspace), so such elements register their host here, typically with a capture that
/// calls <c>CoreWebView2.CapturePreviewAsync</c>; the exporter draws the snapshot over the host's bounds.
/// </summary>
// WAVE2-MERGE: WebView2-based elements (Mermaid, Link/web previews) should call Register(host, capture) when loaded and
// dispose the handle when unloaded; nothing on this branch hosts WebView2 inside a card.
public static class CardSnapshotRegistry
{
    private static readonly object Gate = new();
    private static readonly List<CardSnapshotSource> Sources = [];

    /// <summary>Registers a snapshot source; dispose the returned handle when the host unloads.</summary>
    public static IDisposable Register(FrameworkElement host, Func<CancellationToken, Task<ImageSource?>> captureAsync)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(captureAsync);
        var source = new CardSnapshotSource(host, captureAsync);
        lock (Gate)
        {
            Sources.Add(source);
        }

        return new Registration(source);
    }

    /// <summary>The sources registered right now.</summary>
    public static IReadOnlyList<CardSnapshotSource> Current
    {
        get
        {
            lock (Gate)
            {
                return [.. Sources];
            }
        }
    }

    private sealed class Registration(CardSnapshotSource source) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (Gate)
            {
                Sources.Remove(source);
            }
        }
    }
}
