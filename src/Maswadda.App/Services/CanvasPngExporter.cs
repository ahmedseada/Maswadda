using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Controls;

namespace Maswadda.App.Services;

/// <summary>
/// Renders an entire scratchpad board (background pattern, all items and connections in world coordinates) into a crisp
/// PNG file. Cards that RenderTargetBitmap cannot see (WebView2 content) can supply their own snapshot through
/// <see cref="CardSnapshotRegistry"/>; it is drawn over that card's area.
/// </summary>
public static class CanvasPngExporter
{
    public static async Task ExportBoardToPngAsync(SpatialCanvasControl canvasControl, string outputFilePath, bool includeBackground = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(canvasControl);
        if (string.IsNullOrWhiteSpace(outputFilePath))
        {
            throw new ArgumentException("Output file path is required.", nameof(outputFilePath));
        }

        Elements.LateCard.DrawAll();
        Visual worldVisual = canvasControl.GetExportVisual();
        var snapshots = new List<(FrameworkElement Host, ImageSource Image)>();
        foreach (CardSnapshotSource source in CardSnapshotRegistry.Current)
        {
            if (!source.Host.IsVisible || !source.Host.IsDescendantOf(worldVisual))
            {
                continue;
            }

            try
            {
                if (await source.CaptureAsync(ct) is { } image)
                {
                    snapshots.Add((source.Host, image));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A failed custom snapshot falls back to the normal capture of that card.
            }
        }

        RenderTargetBitmap picture = Draw(canvasControl, snapshots, includeBackground);
        await Task.Run(() => Save(picture, outputFilePath), ct); // packing it takes up to a second, and the place can be slow
    }

    public static void ExportBoardToPng(
        SpatialCanvasControl canvasControl,
        string outputFilePath,
        IReadOnlyList<(FrameworkElement Host, ImageSource Image)>? snapshots = null,
        bool includeBackground = true)
    {
        ArgumentNullException.ThrowIfNull(canvasControl);
        if (string.IsNullOrWhiteSpace(outputFilePath))
        {
            throw new ArgumentException("Output file path is required.", nameof(outputFilePath));
        }

        Save(Draw(canvasControl, snapshots, includeBackground), outputFilePath);
    }

    private static void Save(BitmapSource picture, string outputFilePath)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));

        using FileStream fs = File.Create(outputFilePath);
        encoder.Save(fs);
    }

    private static RenderTargetBitmap Draw(
        SpatialCanvasControl canvasControl,
        IReadOnlyList<(FrameworkElement Host, ImageSource Image)>? snapshots,
        bool includeBackground)
    {
        Elements.LateCard.DrawAll();
        canvasControl.UpdateLayout();
        Emoji.EmojiPictures.Finish();
        canvasControl.UpdateLayout();
        Rect worldBounds = canvasControl.ComputeExportBounds();
        const double maxDim = 4096.0;
        double scale = 1.5;
        if (worldBounds.Width * scale > maxDim || worldBounds.Height * scale > maxDim)
        {
            scale = Math.Min(maxDim / Math.Max(1.0, worldBounds.Width), maxDim / Math.Max(1.0, worldBounds.Height));
        }

        int pixelWidth = Math.Max(400, (int)Math.Ceiling(worldBounds.Width * scale));
        int pixelHeight = Math.Max(300, (int)Math.Ceiling(worldBounds.Height * scale));

        Brush background = canvasControl.Background ?? Brushes.White;
        Matrix previous = canvasControl.BeginWorldExportTransform();
        try
        {
            Visual worldVisual = canvasControl.GetExportVisual();
            var drawingVisual = new DrawingVisual();
            using (DrawingContext dc = drawingVisual.RenderOpen())
            {
                dc.DrawRectangle(background, null, new Rect(0, 0, pixelWidth, pixelHeight));
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.PushTransform(new TranslateTransform(-worldBounds.X, -worldBounds.Y));

                // Same canvas layer as on screen: the pad's background pattern and, when snapping is on, the grid.
                canvasControl.RenderCanvasLayer(dc, new Rect(worldBounds.X, worldBounds.Y, pixelWidth / scale, pixelHeight / scale), includeBackground);
                dc.DrawRectangle(
                    new VisualBrush(worldVisual)
                    {
                        Stretch = Stretch.None,
                        Viewbox = worldBounds,
                        ViewboxUnits = BrushMappingMode.Absolute
                    },
                    null,
                    worldBounds);

                foreach ((FrameworkElement host, ImageSource image) in snapshots ?? [])
                {
                    if (host.IsDescendantOf(worldVisual))
                    {
                        Rect hostWorld = host.TransformToAncestor(worldVisual).TransformBounds(new Rect(host.RenderSize));
                        dc.DrawImage(image, hostWorld);
                    }
                }

                dc.Pop();
                dc.Pop();
            }

            var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(drawingVisual);
            rtb.Freeze();
            return rtb;
        }
        finally
        {
            canvasControl.EndWorldExportTransform(previous);
        }
    }
}
