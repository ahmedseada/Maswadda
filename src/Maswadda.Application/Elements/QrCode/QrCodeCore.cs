using System.Text.Json.Serialization;
using Maswadda.Application.Elements.Shared;
using QRCoder;
using QRCoder.Exceptions;

namespace Maswadda.Application.Elements.QrCode;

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
public sealed class QrCodeData
{
    public string Content { get; set; } = string.Empty;

    public QrErrorCorrection ErrorCorrection { get; set; } = QrErrorCorrection.M;

    /// <summary>Edge length in pixels of the exported PNG (one of <see cref="QrCodeCore.SizeOptions"/>).</summary>
    public int SizePx { get; set; } = QrCodeCore.DefaultSizePx;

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
public sealed class QrCodeCore : IElementCore
{
    public const int DefaultSizePx = 256;

    /// <summary>Contrast below this makes codes hard to scan.</summary>
    public const double MinimumScanContrast = 3.0;

    private readonly QrCodeData _data;

    public QrCodeCore()
        : this(new QrCodeData { Content = "https://example.com" })
    {
    }

    public QrCodeCore(QrCodeData data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _data.Content ??= string.Empty;
        _data.SizePx = NearestSize(_data.SizePx);
        _data.DarkColor = ColorValue.NormalizeHex(_data.DarkColor) ?? "#000000";
        _data.LightColor = ColorValue.NormalizeHex(_data.LightColor) ?? "#FFFFFF";
        if (!Enum.IsDefined(_data.ErrorCorrection))
        {
            _data.ErrorCorrection = QrErrorCorrection.M;
        }
    }

    /// <summary>PNG sizes offered in the size option.</summary>
    public static IReadOnlyList<int> SizeOptions { get; } = [128, 256, 512, 1024];

    /// <summary>Loads a card's TextContent; plain text becomes the encoded content.</summary>
    public static QrCodeCore FromJson(string? textContent)
    {
        if (ElementDataLoader.TryLoad(textContent, out QrCodeData? data))
        {
            return new QrCodeCore(data);
        }

        return string.IsNullOrWhiteSpace(textContent)
            ? new QrCodeCore()
            : new QrCodeCore(new QrCodeData { Content = textContent.Trim() });
    }

    /// <summary>"QR from link": a code for a Link card's URL that remembers its source card.</summary>
    public static QrCodeCore FromLink(string url, Guid? sourceItemId = null) =>
        new(new QrCodeData { Content = url?.Trim() ?? string.Empty, SourceItemId = sourceItemId });

    public string ToJson() => ElementJson.Serialize(_data);

    public string Content
    {
        get => _data.Content;
        set => _data.Content = value ?? string.Empty;
    }

    public QrErrorCorrection ErrorCorrection
    {
        get => _data.ErrorCorrection;
        set => _data.ErrorCorrection = Enum.IsDefined(value) ? value : QrErrorCorrection.M;
    }

    /// <summary>PNG edge length; snapped to the nearest of <see cref="SizeOptions"/>.</summary>
    public int SizePx
    {
        get => _data.SizePx;
        set => _data.SizePx = NearestSize(value);
    }

    public bool QuietZone
    {
        get => _data.QuietZone;
        set => _data.QuietZone = value;
    }

    public string DarkColor
    {
        get => _data.DarkColor;
        set => _data.DarkColor = ColorValue.NormalizeHex(value) ?? _data.DarkColor;
    }

    public string LightColor
    {
        get => _data.LightColor;
        set => _data.LightColor = ColorValue.NormalizeHex(value) ?? _data.LightColor;
    }

    public Guid? SourceItemId => _data.SourceItemId;

    /// <summary>True when the content is an http(s) URL.</summary>
    public bool IsUrl => TryGetUrl(out _);

    /// <summary>True when the chosen colours are too close for reliable scanning (contrast below 3:1).</summary>
    public bool HasLowContrast =>
        ColorValue.ContrastRatio(ColorValue.Parse(_data.DarkColor), ColorValue.Parse(_data.LightColor)) < MinimumScanContrast;

    /// <summary>Encodes the content into modules (no image).</summary>
    public QrRenderResult Render() => Encode(includePng: false);

    /// <summary>Encodes the content and draws a PNG of about <see cref="SizePx"/> pixels for copy or save.</summary>
    public QrRenderResult RenderPng() => Encode(includePng: true);

    /// <summary>A safe file name for "Save PNG", from the card title or the content.</summary>
    public string SuggestedFileName(string? title) => SafeFileName.Create(title, "qr-code", ".png");

    /// <summary>The encoded text.</summary>
    public string ToPlainText() => _data.Content.Trim();

    /// <summary>The title heading and the encoded content (a link for URLs, a quote for other text).</summary>
    public string ToMarkdown(string title)
    {
        string content = _data.Content.Trim();
        string body = TryGetUrl(out Uri? url)
            ? $"QR code for {MarkdownText.Link(content, url.AbsoluteUri)}"
            : content.Length == 0 ? "Empty QR code" : "QR code text:\n\n" + MarkdownText.Blockquote(MarkdownText.Escape(content));
        return MarkdownText.Document(title, body);
    }

    private QrRenderResult Encode(bool includePng)
    {
        string content = _data.Content;
        if (string.IsNullOrEmpty(content))
        {
            return new QrRenderResult(null, null, "Type a link or text to make a QR code.");
        }

        try
        {
            using var generator = new QRCodeGenerator();
            using QRCodeData code = generator.CreateQrCode(content, ToLevel(_data.ErrorCorrection));
            int fullSize = code.ModuleMatrix.Count;
            int trim = _data.QuietZone ? 0 : 4;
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
                int pixelsPerModule = Math.Max(1, (int)Math.Round(_data.SizePx / (double)size, MidpointRounding.AwayFromZero));
                ColorValue dark = ColorValue.Parse(_data.DarkColor);
                ColorValue light = ColorValue.Parse(_data.LightColor);
                using var renderer = new PngByteQRCode(code);
                png = renderer.GetGraphic(pixelsPerModule, [dark.R, dark.G, dark.B, 255], [light.R, light.G, light.B, 255], _data.QuietZone);
            }

            return new QrRenderResult(new QrMatrix(modules), png, null);
        }
        catch (DataTooLongException)
        {
            return new QrRenderResult(
                null,
                null,
                $"Too long for a QR code at level {_data.ErrorCorrection}. Shorten the text or choose level L.");
        }
    }

    private bool TryGetUrl([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? url) =>
        HttpUrl.TryParse(_data.Content, assumeHttps: false, out url);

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
