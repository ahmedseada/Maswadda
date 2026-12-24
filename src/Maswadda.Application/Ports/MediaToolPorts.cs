using Maswadda.Application.Voice;

namespace Maswadda.Application.Ports;

// Model-free audio, image and font tools built on Idrak (idrak-capabilities.md Part 2, groups B and E).
// Every operation leaves the original file untouched: results are new files or in-memory images.
// WAVE2-MERGE: UI surfaces (no UI is wired yet):
//   C/F + B1 Audio card "Enhance ▸ <preset>" -> IAudioEnhancePort (Clean voice = the L1.11 chain, so the separate
//            "Clean audio" action folds into this menu); "Trim silence" -> IAudioClipEditorPort.TrimSilenceAsync;
//            popup audio: Waveform/Spectrogram toggle -> ISpectrogramPort (+ SpectrogramImage.TimeAt to seek) and a
//            drag-selected range "Cut to new card" -> IAudioClipEditorPort.CutRangeAsync.
//   C/F      Image card display toggle "Invert in dark themes" -> IImageSmartInvertPort (cache per path + mtime);
//            Text card "Copy as image" -> ITextStickerPort; File card face + popup for .ttf/.otf/.ttc -> IFontPreviewPort.
//   Recorder WavFileAudioRecorder: blocks through ILiveAudioCleanupPort.Open(44100, 1) when the setting is on, and
//            AudioLevelMeter.Measure(block) posted to the UI bus for the recorder-strip meter.
//   B2       Settings ▸ Audio: "Clean while recording" + "Advanced chain" (ValidateChain); ▸ Appearance: invert toggle.

/// <summary>One-click audio presets (S-B1). Values are stable: they may be saved as a user's last choice.</summary>
public enum AudioEnhancePreset
{
    /// <summary>The L1.11 voice cleanup (RNNoise when installed, else spectral denoise), offered as the first preset.</summary>
    CleanVoice = 0,
    Podcast = 1,
    Lecture = 2,
    PhoneCall = 3,
    HumRemoval = 4,
    Repair = 5,

    /// <summary>The user's own chain (Settings ▸ Audio ▸ Advanced chain).</summary>
    Custom = 99
}

/// <summary>A preset's label, tooltip and processing chain (Idrak <c>AudioPipeline</c> text).</summary>
public sealed record AudioEnhancePresetInfo(AudioEnhancePreset Preset, string Label, string Description, string Chain);

/// <summary>A loudness reading (S-B1 before/after readout).</summary>
/// <param name="IntegratedLufs">ITU-R BS.1770 / EBU R128 integrated loudness, LUFS; null for silence.</param>
/// <param name="SamplePeakDbfs">The largest sample, dBFS (0 = full scale).</param>
/// <param name="Duration">The recording's length.</param>
public sealed record AudioLoudnessReading(double? IntegratedLufs, double SamplePeakDbfs, TimeSpan Duration)
{
    public string Describe() =>
        IntegratedLufs is { } lufs
            ? $"{lufs:0.0} LUFS, peak {SamplePeakDbfs:0.0} dBFS"
            : "silent";
}

/// <summary>The result of <see cref="IAudioEnhancePort.EnhanceAsync"/>.</summary>
public sealed record AudioEnhanceResult(string OutputPath, string Chain, AudioLoudnessReading Before, AudioLoudnessReading After);

/// <summary>Audio FX chain and one-click mastering presets with a loudness readout (S-B1).</summary>
public interface IAudioEnhancePort
{
    /// <summary>The presets in menu order (Custom excluded).</summary>
    IReadOnlyList<AudioEnhancePresetInfo> Presets { get; }

    /// <summary>Checks a custom chain such as <c>highpass=80, dehum, loudness=-16</c>; the message names the bad step.</summary>
    AiResult<string> ValidateChain(string chain);

    /// <summary>Measures a file's integrated loudness and peak.</summary>
    Task<AiResult<AudioLoudnessReading>> MeasureAsync(string audioPath, CancellationToken ct = default);

    /// <summary>
    /// Runs <paramref name="preset"/> (or <paramref name="customChain"/> for <see cref="AudioEnhancePreset.Custom"/>) over
    /// <paramref name="inputPath"/> and writes <paramref name="outputPath"/> (.wav or .mp3, by its extension).
    /// </summary>
    Task<AiResult<AudioEnhanceResult>> EnhanceAsync(
        string inputPath,
        string outputPath,
        AudioEnhancePreset preset,
        string? customChain = null,
        CancellationToken ct = default);
}

/// <summary>
/// Cleans 16-bit PCM blocks as they are recorded (S-B2). Not thread-safe: one recorder thread calls it.
/// </summary>
public interface IPcmBlockProcessor : IDisposable
{
    int SampleRate { get; }

    int Channels { get; }

    /// <summary>The chain it runs.</summary>
    string Chain { get; }

    /// <summary>Cleans one block of interleaved little-endian 16-bit samples; the result may be shorter at first (look-ahead).</summary>
    byte[] Process(ReadOnlySpan<byte> pcm16);

    /// <summary>What the stages still hold when recording stops.</summary>
    byte[] Flush();
}

/// <summary>Live microphone cleanup while recording a voice note (S-B2).</summary>
public interface ILiveAudioCleanupPort
{
    /// <summary>The default live chain (hum cut, noise suppressed, level held steady, peaks limited).</summary>
    string DefaultChain { get; }

    /// <summary>
    /// A processor for blocks at <paramref name="sampleRate"/> and <paramref name="channels"/>; fails when a step of
    /// <paramref name="chain"/> needs the whole recording.
    /// </summary>
    AiResult<IPcmBlockProcessor> Open(int sampleRate, int channels, string? chain = null);
}

/// <summary>Options for <see cref="ISpectrogramPort.RenderAsync"/> (S-B3).</summary>
/// <param name="MaxColumns">The most time columns; long recordings are summarized to this width.</param>
/// <param name="Bands">Mel frequency bands (image height).</param>
/// <param name="MaxFrequency">The top of the frequency axis, Hz.</param>
/// <param name="DynamicRangeDb">Decibels from the loudest cell down to black.</param>
public sealed record SpectrogramRequest(
    int MaxColumns = 1200,
    int Bands = 128,
    double MaxFrequency = 8000,
    double DynamicRangeDb = 80)
{
    public static SpectrogramRequest Default { get; } = new();
}

/// <summary>A rendered spectrogram (S-B3): a heat-map PNG with time left to right and low frequencies at the bottom.</summary>
public sealed record SpectrogramImage(
    byte[] Png,
    int Width,
    int Height,
    TimeSpan Duration,
    double MinFrequency,
    double MaxFrequency)
{
    /// <summary>The time under horizontal position <paramref name="x"/> of an image shown <paramref name="shownWidth"/> wide (click to seek).</summary>
    public TimeSpan TimeAt(double x, double shownWidth) =>
        shownWidth <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromTicks((long)(Duration.Ticks * Math.Clamp(x / shownWidth, 0, 1)));
}

/// <summary>Spectrogram view for Audio cards in the popup (S-B3).</summary>
public interface ISpectrogramPort
{
    Task<AiResult<SpectrogramImage>> RenderAsync(string audioPath, SpectrogramRequest? request = null, CancellationToken ct = default);
}

/// <summary>The result of a clip edit (S-B4).</summary>
public sealed record AudioClipResult(string OutputPath, TimeSpan OriginalDuration, TimeSpan ResultDuration);

/// <summary>Clip trimmer (S-B4): trim silence from both ends, or cut a range into a new file.</summary>
public interface IAudioClipEditorPort
{
    /// <summary>
    /// Cuts the silence at both ends (a frame more than <paramref name="silenceDecibels"/> below the loudest is silence),
    /// keeping <paramref name="padSeconds"/> around the sound; writes .wav or .mp3 by the output's extension.
    /// </summary>
    Task<AiResult<AudioClipResult>> TrimSilenceAsync(
        string inputPath,
        string outputPath,
        double silenceDecibels = 40,
        double padSeconds = 0.15,
        CancellationToken ct = default);

    /// <summary>Copies [<paramref name="start"/>, <paramref name="end"/>) of the input into a new file.</summary>
    Task<AiResult<AudioClipResult>> CutRangeAsync(
        string inputPath,
        string outputPath,
        TimeSpan start,
        TimeSpan end,
        CancellationToken ct = default);
}

/// <summary>Whether an image suits the dark-theme smart invert (S-E1).</summary>
/// <param name="IsLightLineArt">Mostly white with dark strokes and little colour (whiteboards, diagrams, scans).</param>
/// <param name="MeanLuminance">Average brightness, 0 to 1.</param>
/// <param name="LightShare">Share of pixels brighter than 0.8.</param>
/// <param name="MeanSaturation">Average colourfulness, 0 to 1.</param>
public sealed record ImageInvertAnalysis(bool IsLightLineArt, double MeanLuminance, double LightShare, double MeanSaturation);

/// <summary>Dark-theme smart invert for Image cards (S-E1): light-on-dark display without changing the original.</summary>
public interface IImageSmartInvertPort
{
    Task<AiResult<ImageInvertAnalysis>> AnalyzeAsync(string imagePath, CancellationToken ct = default);

    /// <summary>
    /// A PNG of the image with brightness inverted and hues kept (red stays red), contrast stretched; the original file
    /// is not changed. Cache it per file and modification time.
    /// </summary>
    Task<AiResult<byte[]>> RenderInvertedAsync(string imagePath, int maxDimension = 2048, CancellationToken ct = default);
}

/// <summary>Options for a text sticker (S-E2).</summary>
/// <param name="Text">The quote; Arabic is shaped and ordered correctly.</param>
/// <param name="FontPath">A .ttf/.otf/.ttc file, or null for the system's Arabic-capable font.</param>
/// <param name="FontSize">Pixels per em.</param>
/// <param name="TextColorHex">Ink colour, #RRGGBB.</param>
/// <param name="BackgroundHex">Background colour, #RRGGBB, or null for transparent.</param>
/// <param name="MaxWidth">Wrap width in pixels.</param>
/// <param name="Padding">Margin around the text in pixels.</param>
/// <param name="RightToLeft">Paragraph direction, or null to detect it.</param>
public sealed record TextStickerRequest(
    string Text,
    string? FontPath = null,
    float FontSize = 48,
    string TextColorHex = "#1E1E1E",
    string? BackgroundHex = null,
    int MaxWidth = 1200,
    int Padding = 32,
    bool? RightToLeft = null);

/// <summary>A rendered sticker PNG (S-E2).</summary>
public sealed record TextStickerImage(byte[] Png, int Width, int Height);

/// <summary>Arabic/English text sticker and "Copy as image" (S-E2).</summary>
public interface ITextStickerPort
{
    Task<AiResult<TextStickerImage>> RenderAsync(TextStickerRequest request, CancellationToken ct = default);
}

/// <summary>What a font file holds (S-E3).</summary>
/// <param name="Family">Family name.</param>
/// <param name="Style">Style name (Regular, Bold …).</param>
/// <param name="Format">Outline format (TrueType, CFF).</param>
/// <param name="GlyphCount">Glyphs in the face.</param>
/// <param name="UnitsPerEm">Design units per em.</param>
/// <param name="CoveredScripts">Writing systems whose sample letters it has (Latin, Arabic, Cyrillic …).</param>
/// <param name="OpenTypeScripts">Script tags its layout tables name (latn, arab …).</param>
/// <param name="Features">OpenType feature tags for its main script (liga, kern, init, medi …).</param>
public sealed record FontFaceSummary(
    string Family,
    string Style,
    string Format,
    int GlyphCount,
    int UnitsPerEm,
    IReadOnlyList<string> CoveredScripts,
    IReadOnlyList<string> OpenTypeScripts,
    IReadOnlyList<string> Features);

/// <summary>A font file's faces and a rendered sample (S-E3).</summary>
public sealed record FontPreview(IReadOnlyList<FontFaceSummary> Faces, byte[] SamplePng, int SampleWidth, int SampleHeight);

/// <summary>Font file preview for File cards and the popup (S-E3).</summary>
public interface IFontPreviewPort
{
    /// <summary>Whether <paramref name="path"/> has a font extension this port reads (.ttf, .otf, .ttc).</summary>
    bool CanPreview(string path);

    /// <summary>Reads the font and renders <paramref name="sampleText"/> (an Arabic and Latin pangram when null) in its first face.</summary>
    Task<AiResult<FontPreview>> InspectAsync(string fontPath, string? sampleText = null, CancellationToken ct = default);
}

/// <summary>One timed text of a WebVTT file.</summary>
public sealed record SubtitleCue(TimeSpan Start, TimeSpan End, string Text);

/// <summary>Timed texts as a WebVTT file, written by Idrak (Maswadda.Ai.Idrak), for the narrated tour's export.</summary>
public interface ISubtitleWriterPort
{
    /// <summary><paramref name="cues"/> as WebVTT, in order; cues without text are left out.</summary>
    string Vtt(IReadOnlyList<SubtitleCue> cues);
}

/// <summary>
/// Sound files as mono 16-bit PCM (<see cref="PcmAudio"/>): decoded, encoded and resampled by Idrak's audio codecs
/// (Maswadda.Ai.Idrak), for the narrated tour's export and the waveform bars.
/// </summary>
public interface IPcmAudioCodecPort
{
    /// <summary>The sound in <paramref name="file"/> (any format Idrak decodes), its channels mixed to mono, as 16-bit samples.</summary>
    /// <exception cref="InvalidDataException">The bytes are not a sound file Idrak reads, or it is damaged.</exception>
    PcmAudio Decode(byte[] file);

    /// <summary>As <see cref="Decode"/>, for a file on disk.</summary>
    /// <exception cref="InvalidDataException">Idrak has no codec for the file's extension, or the file is damaged or too long to decode whole.</exception>
    PcmAudio DecodeFile(string path);

    /// <summary>A mono 16-bit PCM WAV file of <paramref name="audio"/>.</summary>
    byte[] EncodeWav(PcmAudio audio);

    /// <summary><paramref name="audio"/> at <paramref name="sampleRate"/> (itself when it is there already).</summary>
    PcmAudio Resample(PcmAudio audio, int sampleRate);
}
