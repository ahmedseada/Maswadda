using System.IO;
using System.Windows.Media;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>Any other file: name, size, missing flag and caption; opens in its default app. Font files get a preview.</summary>
public sealed class GenericFileElementDefinition : FileElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.File;
    public override string DisplayName => "File";
    public override IReadOnlyList<string> OtherNames => ["document", "attachment", "ملف", "مستند"];
    public override string IconKey => "IconAttach";
    public override int SliderOrder => 40;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new GenericFileElementViewModel(this, model, services);
}

/// <summary>
/// Generic file card. For .ttf / .otf / .ttc files it shows G's font preview (S-E3): a rendered Arabic and Latin
/// sample and what the font holds (family, style, format, glyphs, scripts, OpenType features).
/// </summary>
public sealed class GenericFileElementViewModel : FileElementViewModel
{
    private ImageSource? _fontSample;
    private string? _fontSummary;
    private string? _fontPreviewStatus;
    private string? _inspectedPath;
    private CancellationTokenSource? _fontCts;

    public GenericFileElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>True when the file is a font the preview can read.</summary>
    public bool IsFontFile => ResolvedFilePath is { } path && Tools?.FontPreview?.CanPreview(path) == true;

    public ImageSource? FontSample
    {
        get => _fontSample;
        private set
        {
            if (SetProperty(ref _fontSample, value))
            {
                OnPropertyChanged(nameof(HasFontPreview));
            }
        }
    }

    /// <summary>"Amiri Regular · TrueType · 1,234 glyphs · Arabic, Latin · liga, kern, init".</summary>
    public string? FontSummary
    {
        get => _fontSummary;
        private set => SetProperty(ref _fontSummary, value);
    }

    /// <summary>"Reading font…" or why the preview is missing; null when the preview shows.</summary>
    public string? FontPreviewStatus
    {
        get => _fontPreviewStatus;
        private set => SetProperty(ref _fontPreviewStatus, value);
    }

    public bool HasFontPreview => _fontSample is not null;

    /// <summary>One-line description of a font face for the card.</summary>
    public static string DescribeFace(FontFaceSummary face)
    {
        ArgumentNullException.ThrowIfNull(face);
        var parts = new List<string> { $"{face.Family} {face.Style}".Trim(), face.Format, $"{face.GlyphCount:N0} glyphs" };
        if (face.CoveredScripts.Count > 0)
        {
            parts.Add(string.Join(", ", face.CoveredScripts));
        }

        if (face.Features.Count > 0)
        {
            parts.Add(string.Join(", ", face.Features.Take(8)));
        }

        return string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    /// <summary>Reads the font and renders its sample (off the UI thread); does nothing for other files.</summary>
    public async Task LoadFontPreviewAsync()
    {
        string? path = ResolvedFilePath;
        if (Tools?.FontPreview is not { } port || string.IsNullOrWhiteSpace(path) || !port.CanPreview(path))
        {
            return;
        }

        if (!await QuickDisk.FileExistsAsync(path))
        {
            FontPreviewStatus = "Font file missing on disk.";
            return;
        }

        if (string.Equals(_inspectedPath, path, StringComparison.OrdinalIgnoreCase) && FontSample is not null)
        {
            return;
        }

        _inspectedPath = path;
        _fontCts?.Cancel();
        _fontCts?.Dispose();
        _fontCts = new CancellationTokenSource();
        CancellationToken ct = _fontCts.Token;
        FontPreviewStatus = "Reading font…";

        AiResult<FontPreview> result;
        try
        {
            result = await Task.Run(() => port.InspectAsync(path, null, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (IsDisposed || ct.IsCancellationRequested)
        {
            return;
        }

        if (!result.IsSuccess)
        {
            FontPreviewStatus = $"No font preview: {result.Message ?? "the font could not be read."}";
            return;
        }

        FontSample = PngImages.Decode(result.Value!.SamplePng);
        FontSummary = result.Value.Faces.Count switch
        {
            0 => null,
            1 => DescribeFace(result.Value.Faces[0]),
            _ => $"{DescribeFace(result.Value.Faces[0])} (+{result.Value.Faces.Count - 1} more faces)"
        };
        FontPreviewStatus = FontSample is null ? "No font preview: the sample could not be shown." : null;
    }

    protected override void LoadElementData()
    {
        base.LoadElementData();
        _ = LoadFontPreviewSafelyAsync();
    }

    protected override void OnDisposing()
    {
        _fontCts?.Cancel();
        _fontCts?.Dispose();
        _fontCts = null;
        base.OnDisposing();
    }

    private async Task LoadFontPreviewSafelyAsync()
    {
        try
        {
            await LoadFontPreviewAsync();
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Font preview skipped for {ItemId}.", Id);
            FontPreviewStatus = "No font preview: the font could not be read.";
        }
    }
}
