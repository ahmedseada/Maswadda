using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Services;

/// <summary>
/// Defensive WPF implementation of <see cref="IClipboardPort"/> that retries transient
/// Win32 STA clipboard lock errors and never throws unhandled exceptions to the UI thread.
/// </summary>
public sealed class WpfClipboardPort : IClipboardPort
{
    private const int MaxAttempts = 5;
    private const int RetryDelayMs = 25;

    private readonly ILogger<WpfClipboardPort> _logger;

    public WpfClipboardPort(ILogger<WpfClipboardPort> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public ClipboardPayload InspectClipboard()
    {
        ClipboardPayload? result = TryWithClipboardRetry(() =>
        {
            if (Clipboard.ContainsImage())
            {
                BitmapSource? source = Clipboard.GetImage();
                if (source is not null)
                {
                    byte[] pngBytes = EncodeBitmapAsPng(source);
                    if (pngBytes.Length > 0)
                    {
                        return new ClipboardPayload(
                            ClipboardPayloadKind.ImagePng,
                            ImagePngBytes: pngBytes,
                            ImageWidth: source.PixelWidth,
                            ImageHeight: source.PixelHeight);
                    }
                }
            }

            if (Clipboard.ContainsFileDropList())
            {
                StringCollection files = Clipboard.GetFileDropList();
                List<string> paths = [];
                foreach (string? entry in files)
                {
                    if (!string.IsNullOrWhiteSpace(entry))
                    {
                        paths.Add(entry);
                    }
                }

                if (paths.Count > 0)
                {
                    return new ClipboardPayload(ClipboardPayloadKind.Files, FilePaths: paths);
                }
            }

            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return new ClipboardPayload(ClipboardPayloadKind.Text, Text: text);
                }
            }

            return new ClipboardPayload(ClipboardPayloadKind.Empty);
        }, "InspectClipboard");

        return result ?? new ClipboardPayload(ClipboardPayloadKind.Empty);
    }

    /// <inheritdoc />
    public void SetText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        TryWithClipboardRetry(() =>
        {
            Clipboard.SetText(text);
            return true;
        }, "SetText");
    }

    /// <inheritdoc />
    public void SetImageFromFile(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return;
        }

        TryWithClipboardRetry(() =>
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.UriSource = new Uri(imagePath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();

            Clipboard.SetImage(bitmap);
            return true;
        }, "SetImageFromFile");
    }

    /// <inheritdoc />
    public void SetCards(ClipboardCards cards, string text)
    {
        ArgumentNullException.ThrowIfNull(cards);
        TryWithClipboardRetry(() =>
        {
            var data = new DataObject();
            if (!string.IsNullOrEmpty(text))
            {
                data.SetText(text);
            }

            // A stream is put there byte for byte; any other object would be serialized.
            data.SetData(ClipboardCards.Format, new MemoryStream(Encoding.ASCII.GetBytes(cards.Write() + '\0')));
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }, "SetCards");
    }

    /// <inheritdoc />
    public ClipboardCards? GetCards() =>
        TryWithClipboardRetry(() =>
        {
            if (!Clipboard.ContainsData(ClipboardCards.Format)
                || Clipboard.GetData(ClipboardCards.Format) is not MemoryStream { Length: <= ClipboardCards.MaxLength } stream)
            {
                return null;
            }

            // Windows may hand back a longer block than was put there: the text ends at the first zero.
            return ClipboardCards.Read(Encoding.ASCII.GetString(stream.ToArray()).Split('\0')[0]);
        }, "GetCards");

    private static byte[] EncodeBitmapAsPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private T? TryWithClipboardRetry<T>(Func<T> action, string operationName)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                return action();
            }
            catch (COMException ex) when (attempt < MaxAttempts)
            {
                _logger.LogDebug(ex, "Clipboard contention during {Operation} (attempt {Attempt}/{Max}).",
                    operationName, attempt, MaxAttempts);
                Thread.Sleep(RetryDelayMs);
            }
            catch (ExternalException ex) when (attempt < MaxAttempts)
            {
                _logger.LogDebug(ex, "Clipboard external lock during {Operation} (attempt {Attempt}/{Max}).",
                    operationName, attempt, MaxAttempts);
                Thread.Sleep(RetryDelayMs);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Clipboard operation {Operation} failed safely.", operationName);
                return default;
            }
        }

        _logger.LogWarning("Clipboard operation {Operation} exhausted {Max} retry attempts.", operationName, MaxAttempts);
        return default;
    }
}
