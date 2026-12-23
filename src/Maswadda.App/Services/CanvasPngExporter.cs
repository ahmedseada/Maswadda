using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Controls;

namespace Maswadda.App.Services;

/// <summary>Renders an entire scratchpad board (all items and connections in world coordinates) into a crisp PNG file.</summary>
public static class CanvasPngExporter
{
    public static void ExportBoardToPng(SpatialCanvasControl canvasControl, string outputFilePath)
    {
        ArgumentNullException.ThrowIfNull(canvasControl);
        if (string.IsNullOrWhiteSpace(outputFilePath))
        {
            throw new ArgumentException("Output file path is required.", nameof(outputFilePath));
        }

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
                dc.DrawRectangle(
                    new VisualBrush(worldVisual)
                    {
                        Stretch = Stretch.None,
                        Viewbox = worldBounds,
                        ViewboxUnits = BrushMappingMode.Absolute
                    },
                    null,
                    worldBounds);
                dc.Pop();
                dc.Pop();
            }

            var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(drawingVisual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));

            using FileStream fs = File.Create(outputFilePath);
            encoder.Save(fs);
        }
        finally
        {
            canvasControl.EndWorldExportTransform(previous);
        }
    }
}
