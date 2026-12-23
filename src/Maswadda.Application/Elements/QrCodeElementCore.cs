using System.Text.Json.Serialization;
using QRCoder;
using QRCoder.Exceptions;

namespace Maswadda.Application.Elements;

/// <summary>QR error-correction level: how much of the code can be damaged and still scan (L 7%, M 15%, Q 25%, H 30%).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QrErrorCorrection>))]
public enum QrErrorCorrection
{
    L,
    M,
    Q,
    H
}

/// <summary>Stored data of a QrCode card.</summary>
public sealed class QrCodeElementData
{
    public string Content { get; set; } = string.Empty;

    public QrErrorCorrection ErrorCorrection { get; set; } = QrErrorCorrection.M;

    /// <summary>Edge length in pixels of the exported PNG (one of <see cref="QrCodeElementCore.SizeOptions"/>).</summary>
    public int SizePx { get; set; } = QrCodeElementCore.DefaultSizePx;

    /// <summary>Draws the white border scanners need around the code.</summary>
    public bool QuietZone { get; set; } = true;

    public string DarkColor { get; set; } = "#000000";

    public string LightColor { get; set; } = "#FFFFFF";

    /// <summary>The Link card this code was made from ("QR from link"), if any.</summary>
    public Guid? SourceItemId { get; set; }
}

/// <summary>The modules of a QR symbol: <c>true</c> is a dark square. Includes the quiet zone when requested.</summary>
public sealed class QrMatrix
{
    private readonly bool[,] _modules;

    internal QrMatrix(bool[,] modules)
    {
        _modules = modules;
    }

    /// <summary>Modules per side.</summary>
    public int Size => _modules.GetLength(0);

    public bool IsDark(int row, int column) => _modules[row, column];
}

/// <summary>Outcome of encoding: a matrix (and PNG when requested) or a readable error.</summary>
public sealed record QrRenderResult(QrMatrix? Matrix, byte[]? Png, string? Error)
{
    public bool IsSuccess => Error is null && Matrix is not null;
}

/// <summary>
/// QrCode element core: text or URL to a QR symbol (QRCoder), size and error-correction options, PNG bytes for
/// copy/save, and "QR from link".
/// </summary>
public sealed partial class QrCodeElementCore : ElementCoreBase<QrCodeElementData>
{
    public const int DefaultSizePx = 256;

    /// <summary>Contrast below this makes codes hard to scan.</summary>
    public const double MinimumScanContrast = 3.0;

    public QrCodeElementCore(QrCodeElementData? data = null)
        : base(data ?? CreateDefaultData())
    {
        Data.Content ??= string.Empty;
        Data.SizePx = NearestSize(Data.SizePx);
        Data.DarkColor = ColorValue.NormalizeHex(Data.DarkColor) ?? "#000000";
        Data.LightColor = ColorValue.NormalizeHex(Data.LightColor) ?? "#FFFFFF";
        if (!Enum.IsDefined(Data.ErrorCorrection))
        {
            Data.ErrorCorrection = QrErrorCorrection.M;
        }
    }

    /// <summary>PNG sizes offered in the size option.</summary>
    public static IReadOnlyList<int> SizeOptions { get; } = [128, 256, 512, 1024];

    /// <summary>Loads a card's TextContent; plain text becomes the encoded content.</summary>
    public static QrCodeElementCore Load(string? stored) =>
        new(LoadData(stored, CreateDefaultData, legacy => new QrCodeElementData { Content = legacy.Trim() }));

    public static QrCodeElementData CreateDefaultData() => new() { Content = "https://example.com" };

    /// <summary>"QR from link": a code for a Link card's URL that remembers its source card.</summary>
    public static QrCodeElementCore FromLink(string url, Guid? sourceItemId = null) =>
        new(new QrCodeElementData { Content = url?.Trim() ?? string.Empty, SourceItemId = sourceItemId });

    public string Content
    {
        get => Data.Content;
        set => Data.Content = value ?? string.Empty;
    }

    public QrErrorCorrection ErrorCorrection
    {
        get => Data.ErrorCorrection;
        set => Data.ErrorCorrection = Enum.IsDefined(value) ? value : QrErrorCorrection.M;
    }

    /// <summary>PNG edge length; snapped to the nearest of <see cref="SizeOptions"/>.</summary>
    public int SizePx
    {
        get => Data.SizePx;
        set => Data.SizePx = NearestSize(value);
    }

    public bool QuietZone
    {
        get => Data.QuietZone;
        set => Data.QuietZone = value;
    }

    public string DarkColor
    {
        get => Data.DarkColor;
        set => Data.DarkColor = ColorValue.NormalizeHex(value) ?? Data.DarkColor;
    }

    public string LightColor
    {
        get => Data.LightColor;
        set => Data.LightColor = ColorValue.NormalizeHex(value) ?? Data.LightColor;
    }

    public Guid? SourceItemId => Data.SourceItemId;

    /// <summary>True when the content is an http(s) URL.</summary>
    public bool IsUrl => TryGetUrl(out _);

    /// <summary>True when the chosen colours are too close for reliable scanning (contrast below 3:1).</summary>
    public bool HasLowContrast =>
        ColorValue.ContrastRatio(ColorValue.Parse(Data.DarkColor), ColorValue.Parse(Data.LightColor)) < MinimumScanContrast;

    /// <summary>Encodes the content into modules (no image).</summary>
    public QrRenderResult Render() => Encode(includePng: false);

    /// <summary>Encodes the content and draws a PNG of about <see cref="SizePx"/> pixels for copy or save.</summary>
    public QrRenderResult RenderPng() => Encode(includePng: true);

    /// <summary>A safe file name for "Save PNG", from the card title or the content.</summary>
    public string SuggestedFileName(string? title) => SafeFileName.Create(title, "qr-code", ".png");

    /// <summary>The encoded text.</summary>
    public override string ToPlainText() => Data.Content.Trim();

    /// <summary>The title heading and the encoded content (a link for URLs, a quote for other text).</summary>
    public override string ToMarkdown(string title)
    {
        string content = Data.Content.Trim();
        string body = TryGetUrl(out Uri? url)
            ? $"QR code for {MarkdownExtras.Link(content, url.AbsoluteUri)}"
            : content.Length == 0 ? "Empty QR code" : "QR code text:\n\n" + MarkdownExtras.Blockquote(MarkdownExtras.EscapeBlock(content));
        return MarkdownBlocks.Heading(title) + body;
    }

    private QrRenderResult Encode(bool includePng)
    {
        string content = Data.Content;
        if (string.IsNullOrEmpty(content))
        {
            return new QrRenderResult(null, null, "Type a link or text to make a QR code.");
        }

        try
        {
            using var generator = new QRCodeGenerator();
            using QRCodeData code = generator.CreateQrCode(content, ToLevel(Data.ErrorCorrection));
            int fullSize = code.ModuleMatrix.Count;
            int trim = Data.QuietZone ? 0 : 4;
            int size = fullSize - (2 * trim);
            var modules = new bool[size, size];
            for (int row = 0; row < size; row++)
            {
                for (int column = 0; column < size; column++)
                {
                    modules[row, column] = code.ModuleMatrix[row + trim][column + trim];
                }
            }

            byte[]? png = null;
            if (includePng)
            {
                int pixelsPerModule = Math.Max(1, (int)Math.Round(Data.SizePx / (double)size, MidpointRounding.AwayFromZero));
                ColorValue dark = ColorValue.Parse(Data.DarkColor);
                ColorValue light = ColorValue.Parse(Data.LightColor);
                using var renderer = new PngByteQRCode(code);
                png = renderer.GetGraphic(pixelsPerModule, [dark.R, dark.G, dark.B, 255], [light.R, light.G, light.B, 255], Data.QuietZone);
            }

            return new QrRenderResult(new QrMatrix(modules), png, null);
        }
        catch (DataTooLongException)
        {
            return new QrRenderResult(
                null,
                null,
                $"Too long for a QR code at level {Data.ErrorCorrection}. Shorten the text or choose level L.");
        }
    }

    private bool TryGetUrl([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? url) =>
        HttpUrl.TryParse(Data.Content, assumeHttps: false, out url);

    private static int NearestSize(int requested) =>
        SizeOptions.OrderBy(option => Math.Abs(option - requested)).ThenBy(option => option).First();

    private static QRCodeGenerator.ECCLevel ToLevel(QrErrorCorrection level) => level switch
    {
        QrErrorCorrection.L => QRCodeGenerator.ECCLevel.L,
        QrErrorCorrection.Q => QRCodeGenerator.ECCLevel.Q,
        QrErrorCorrection.H => QRCodeGenerator.ECCLevel.H,
        _ => QRCodeGenerator.ECCLevel.M
    };
}
