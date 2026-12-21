using Maswadda.Domain.Enums;

namespace Maswadda.Application.Services;

/// <summary>Maps file extensions and clipboard text to canvas item types and sensible card dimensions.</summary>
public static class FileTypeClassifier
{
    private static readonly Dictionary<string, (CanvasItemType Type, string Mime)> ExtensionMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = (CanvasItemType.Image, "image/png"),
            [".jpg"] = (CanvasItemType.Image, "image/jpeg"),
            [".jpeg"] = (CanvasItemType.Image, "image/jpeg"),
            [".webp"] = (CanvasItemType.Image, "image/webp"),
            [".bmp"] = (CanvasItemType.Image, "image/bmp"),
            [".gif"] = (CanvasItemType.Image, "image/gif"),
            [".tif"] = (CanvasItemType.Image, "image/tiff"),
            [".tiff"] = (CanvasItemType.Image, "image/tiff"),

            [".wav"] = (CanvasItemType.Audio, "audio/wav"),
            [".mp3"] = (CanvasItemType.Audio, "audio/mpeg"),
            [".m4a"] = (CanvasItemType.Audio, "audio/mp4"),
            [".aac"] = (CanvasItemType.Audio, "audio/aac"),
            [".flac"] = (CanvasItemType.Audio, "audio/flac"),
            [".ogg"] = (CanvasItemType.Audio, "audio/ogg"),
            [".opus"] = (CanvasItemType.Audio, "audio/opus"),
            [".wma"] = (CanvasItemType.Audio, "audio/x-ms-wma"),

            [".mp4"] = (CanvasItemType.Video, "video/mp4"),
            [".mkv"] = (CanvasItemType.Video, "video/x-matroska"),
            [".webm"] = (CanvasItemType.Video, "video/webm"),
            [".mov"] = (CanvasItemType.Video, "video/quicktime"),
            [".avi"] = (CanvasItemType.Video, "video/x-msvideo"),
            [".wmv"] = (CanvasItemType.Video, "video/x-ms-wmv"),

            [".pdf"] = (CanvasItemType.Pdf, "application/pdf"),

            [".txt"] = (CanvasItemType.Text, "text/plain"),
            [".md"] = (CanvasItemType.Text, "text/markdown"),
            [".json"] = (CanvasItemType.Text, "application/json"),
            [".log"] = (CanvasItemType.Text, "text/plain")
        };

    public static (CanvasItemType Type, string MimeType) ClassifyFile(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        if (!string.IsNullOrEmpty(ext) && ExtensionMap.TryGetValue(ext, out var entry))
        {
            return entry;
        }

        return (CanvasItemType.File, "application/octet-stream");
    }

    public static bool IsWebUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               !trimmed.Contains('\n');
    }

    public static (double Width, double Height) GetDefaultSize(CanvasItemType type, int? imageWidth = null, int? imageHeight = null) =>
        type switch
        {
            CanvasItemType.Text => (280, 170),
            CanvasItemType.Image => ComputeImageCardSize(imageWidth, imageHeight),
            CanvasItemType.Audio => (300, 128),
            CanvasItemType.Video => (300, 180),
            CanvasItemType.Pdf => (260, 145),
            CanvasItemType.Link => (280, 120),
            _ => (250, 120)
        };

    private static (double Width, double Height) ComputeImageCardSize(int? imageWidth, int? imageHeight)
    {
        if (imageWidth is > 0 && imageHeight is > 0)
        {
            double width = Math.Clamp(imageWidth.Value, 220.0, 420.0);
            double aspect = (double)imageHeight.Value / imageWidth.Value;
            double imageAreaHeight = Math.Clamp(width * aspect, 140.0, 340.0);
            // Extra space accommodates header + optional caption underneath.
            return (width, imageAreaHeight + 76.0);
        }

        return (320, 260);
    }
}
