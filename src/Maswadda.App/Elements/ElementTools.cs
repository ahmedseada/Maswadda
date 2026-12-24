using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>
/// The model-free tools (Idrak extras, agent G's ports) and app services that element view models and the preview
/// use for their own actions: Clean text, Copy as image, audio Enhance / Trim silence, the spectrogram, transcript
/// search, the dark-theme image invert and the font preview. One instance comes from DI and reaches every element
/// through <see cref="ElementServices.Tools"/>. Every member is optional: an element hides or disables the action
/// (with a tooltip saying why) when its tool is missing, and unit tests build elements without any.
/// </summary>
public sealed class ElementTools
{
    public ElementTools(
        ISettingsService? settings = null,
        IDialogService? dialogs = null,
        IClipboardPort? clipboard = null,
        IOperationTracker? operations = null,
        ITextCleanerPort? textCleaner = null,
        ITextStickerPort? textSticker = null,
        ITextSearchMatcherPort? textSearch = null,
        IAudioEnhancePort? audioEnhance = null,
        IAudioClipEditorPort? audioClipEditor = null,
        ISpectrogramPort? spectrogram = null,
        IImageSmartInvertPort? imageInvert = null,
        IFontPreviewPort? fontPreview = null,
        IPcmAudioCodecPort? audioCodec = null)
    {
        Settings = settings;
        Dialogs = dialogs;
        Clipboard = clipboard;
        Operations = operations;
        TextCleaner = textCleaner;
        TextSticker = textSticker;
        TextSearch = textSearch;
        AudioEnhance = audioEnhance;
        AudioClipEditor = audioClipEditor;
        Spectrogram = spectrogram;
        ImageInvert = imageInvert;
        FontPreview = fontPreview;
        AudioCodec = audioCodec;
    }

    public ISettingsService? Settings { get; }

    /// <summary>Confirm / alert dialogs (the "show result, then apply or discard" step of user-started actions).</summary>
    public IDialogService? Dialogs { get; }

    public IClipboardPort? Clipboard { get; }

    /// <summary>The app-wide progress list; element jobs also register there so long work is visible everywhere.</summary>
    public IOperationTracker? Operations { get; }

    public ITextCleanerPort? TextCleaner { get; }

    public ITextStickerPort? TextSticker { get; }

    public ITextSearchMatcherPort? TextSearch { get; }

    public IAudioEnhancePort? AudioEnhance { get; }

    public IAudioClipEditorPort? AudioClipEditor { get; }

    public ISpectrogramPort? Spectrogram { get; }

    public IImageSmartInvertPort? ImageInvert { get; }

    public IFontPreviewPort? FontPreview { get; }

    /// <summary>Decodes sound files for the waveform bars.</summary>
    public IPcmAudioCodecPort? AudioCodec { get; }

    /// <summary>Asks the user to approve a result; true when there is no dialog service (headless tests).</summary>
    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel, string cancelLabel = "Discard") =>
        Dialogs?.ConfirmAsync(title, message, confirmLabel, cancelLabel, DialogTone.Info) ?? Task.FromResult(true);
}
