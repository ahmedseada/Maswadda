using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>Voice note / audio clip with inline playback and a waveform; transcripts and subtitles live in the preview.</summary>
public sealed class AudioElementDefinition : FileElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Audio;
    public override string DisplayName => "Audio";
    public override string? SettingsKey => nameof(AppSettings.AutoPlayMediaInPreview);
    public override IReadOnlyList<string> OtherNames => ["sound", "music", "voice", "recording", "صوت", "تسجيل"];
    public override string BadgeColor => "#D97706";
    public override string IconKey => "IconMic";
    public override int SliderOrder => 10;
    public override string? ResourceDictionaryPath => "Elements/Files/AudioElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new AudioElementViewModel(this, model, services);
}

/// <summary>Audio element: inline MediaPlayer playback with progress on a PCM waveform, plus the audio AI actions.</summary>
public sealed class AudioElementViewModel : FileElementViewModel
{
    private MediaPlayer? _audioPlayer;
    private DispatcherTimer? _audioProgressTimer;
    private CancellationTokenSource? _spectrumCts;
    private bool _isPlayingAudio;
    private ICommand? _enhanceCommand;
    private ICommand? _trimSilenceCommand;

    public AudioElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        TogglePlayAudioCommand = new RelayCommand(TogglePlayAudio, () => CanPlayAudio, ex => Notifications.ReportCrash("Audio Playback", ex));
    }

    public ObservableCollection<SpectrumBarViewModel> SpectrumBars { get; } = [];

    public ICommand TogglePlayAudioCommand { get; }

    public bool CanPlayAudio => HasFileOnDisk;

    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        private set => SetProperty(ref _isPlayingAudio, value);
    }

    /// <summary>The preview offers the media player, subtitles and the timed transcript.</summary>
    public override bool UsesSpecializedPreview => true;

    public override void StopMedia()
    {
        try
        {
            _audioProgressTimer?.Stop();
            _audioProgressTimer = null;
            foreach (SpectrumBarViewModel bar in SpectrumBars)
            {
                bar.IsActive = false;
            }

            if (_audioPlayer is not null)
            {
                _audioPlayer.Stop();
                _audioPlayer.Close();
                _audioPlayer.MediaFailed -= OnAudioMediaFailed;
                _audioPlayer.MediaEnded -= OnAudioMediaEnded;
                _audioPlayer = null;
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Ignored error stopping inline audio player for {ItemId}.", Id);
        }
        finally
        {
            IsPlayingAudio = false;
        }
    }

    /// <summary>Rebuilds the waveform after the audio file changed (clean-up, denoise).</summary>
    public override void ReloadMedia()
    {
        StopMedia();
        StartAsyncSpectrumLoad();
    }

    protected override void LoadElementData()
    {
        if (_spectrumCts is null)
        {
            StartAsyncSpectrumLoad();
        }
    }

    protected override void OnModelRefreshed()
    {
        base.OnModelRefreshed();
        OnPropertyChanged(nameof(CanPlayAudio));
        ((RelayCommand)TogglePlayAudioCommand).NotifyCanExecuteChanged();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        BoardViewModel b = context.Board;
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        actions.Add("audio.transcribe", "Transcribe Voice Note (Idrak)", b.TranscribePrimaryAudioCommand, ActionGroups.Ai, 0, Everywhere, requiresAi: true);

        // ONE clean-up entry: Enhance ▸ presets (Clean voice = the old L1.11 "Clean audio"), then Trim silence.
        // Both write a new file and, after the user approves the result, add it as a linked card (the original stays).
        actions.Add(BuildEnhanceAction(Everywhere));
        actions.Add(new ActionDescriptor("audio.trimSilence", "Trim Silence", TrimSilenceCommand)
        {
            Group = ActionGroups.Element,
            Order = 11,
            Placement = Everywhere,
            IsEnabled = CanRunTool(Tools?.AudioClipEditor),
            ToolTip = ToolTipFor(Tools?.AudioClipEditor, "Cut the silence at both ends into a new linked Audio card (the original is not changed)")
        });
        actions.Add("audio.exportMp3", "Export as MP3... (Idrak.Audio)", b.ExportPrimaryAudioAsMp3Command, ActionGroups.Ai, 20, Everywhere,
            toolTip: "Export audio clip as MP3 (Idrak.Audio)");
        actions.Add("audio.splitSilence", "Split by Silence into Cards", b.SplitPrimaryAudioBySilenceCommand, ActionGroups.Ai, 30, Everywhere,
            toolTip: "Split recording into sequential linked Audio cards at pauses (L2.15)", requiresAi: true);
    }

    /// <summary>Runs one Enhance preset (parameter: an <see cref="AudioEnhancePreset"/>).</summary>
    public ICommand EnhanceCommand => _enhanceCommand ??= new AsyncRelayCommand<object>(
        p => p is AudioEnhancePreset preset ? EnhanceAsync(preset) : Task.CompletedTask,
        _ => !Job.IsRunning,
        ex => Notifications.ReportCrash("Enhance Audio", ex));

    /// <summary>Trims the silence at both ends into a new linked card.</summary>
    public ICommand TrimSilenceCommand => _trimSilenceCommand ??= new AsyncRelayCommand(
        TrimSilenceAsync,
        () => !Job.IsRunning,
        ex => Notifications.ReportCrash("Trim Silence", ex));

    /// <summary>The "Enhance ▸" action: one child per preset, Clean voice first.</summary>
    public ActionDescriptor BuildEnhanceAction(ActionPlacement placement)
    {
        IAudioEnhancePort? port = Tools?.AudioEnhance;
        IReadOnlyList<AudioEnhancePresetInfo> presets = port?.Presets ?? [];
        return new ActionDescriptor("audio.enhance", "Enhance ▸")
        {
            Group = ActionGroups.Element,
            Order = 10,
            Placement = placement,
            IsEnabled = CanRunTool(port) && presets.Count > 0,
            ToolTip = ToolTipFor(port, "Clean up or master the recording with a preset; the result is added as a new linked card after you approve it"),
            Children = presets
                .Select(p => new ActionDescriptor($"audio.enhance.{p.Preset}", p.Label, EnhanceCommand, p.Preset) { ToolTip = p.Description })
                .ToList()
        };
    }

    /// <summary>
    /// Runs an Enhance preset with progress and Cancel on the card, shows the loudness before/after, and on approval
    /// adds the enhanced file as a new Audio card linked to this one. Nothing is changed when cancelled or discarded.
    /// </summary>
    public Task EnhanceAsync(AudioEnhancePreset preset)
    {
        IAudioEnhancePort? port = Tools?.AudioEnhance;
        string label = port?.Presets.FirstOrDefault(p => p.Preset == preset)?.Label ?? preset.ToString();
        return RunDerivedAudioAsync(
            "Enhance Audio",
            port,
            $"Enhancing audio ({label})…",
            async (input, output, ct) =>
            {
                AiResult<AudioEnhanceResult> result = await port!.EnhanceAsync(input, output, preset, null, ct).ConfigureAwait(false);
                return result.IsSuccess
                    ? new DerivedAudio(
                        $"{label}: loudness {result.Value!.Before.Describe()} → {result.Value.After.Describe()}.",
                        result.Value.After.Duration,
                        $"{Title} ({label})",
                        label)
                    : DerivedAudio.Failed(result.Message);
            });
    }

    /// <summary>Trims the silence at both ends (progress + Cancel), then on approval adds the result as a linked card.</summary>
    public Task TrimSilenceAsync()
    {
        IAudioClipEditorPort? port = Tools?.AudioClipEditor;
        return RunDerivedAudioAsync(
            "Trim Silence",
            port,
            "Trimming silence…",
            async (input, output, ct) =>
            {
                AiResult<AudioClipResult> result = await port!.TrimSilenceAsync(input, output, ct: ct).ConfigureAwait(false);
                return result.IsSuccess
                    ? new DerivedAudio(
                        $"Trimmed from {FormatSpan(result.Value!.OriginalDuration)} to {FormatSpan(result.Value.ResultDuration)}.",
                        result.Value.ResultDuration,
                        $"{Title} (trimmed)",
                        "trimmed")
                    : DerivedAudio.Failed(result.Message);
            });
    }

    /// <summary>What a derived-audio run produced: the summary shown for approval and the new card's title and link label.</summary>
    private sealed record DerivedAudio(string Summary, TimeSpan Duration, string CardTitle, string LinkLabel, string? Error = null)
    {
        public static DerivedAudio Failed(string? error) => new(string.Empty, TimeSpan.Zero, string.Empty, string.Empty, error ?? "The audio tool failed.");
    }

    private async Task RunDerivedAudioAsync(
        string actionName,
        object? port,
        string progressText,
        Func<string, string, CancellationToken, Task<DerivedAudio>> run)
    {
        string? input = ResolvedFilePath;
        if (port is null || Tools is null)
        {
            Notifications.Publish(actionName, "This audio tool is not available in this build.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        if (string.IsNullOrWhiteSpace(input) || !await QuickDisk.FileExistsAsync(input))
        {
            Notifications.Publish(actionName, "The audio file could not be found on disk.", ToastSeverity.Warning, NotificationCategory.System, input);
            return;
        }

        if (Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        StopMedia();
        string output = AllocateDerivedAudioFile(out string relativePath);
        DerivedAudio? produced = null;
        bool finished = await Job.RunAsync(progressText, async ct =>
        {
            produced = await Task.Run(() => run(input, output, ct), ct).ConfigureAwait(true);
        });

        if (!finished || produced is null || produced.Error is not null || !await QuickDisk.FileExistsAsync(output))
        {
            await DiscardDerivedFileAsync(relativePath);
            if (finished)
            {
                Notifications.Publish(actionName, produced?.Error ?? "The audio tool produced no file.", ToastSeverity.Warning, NotificationCategory.Feature);
            }

            return;
        }

        bool keep = await Tools.ConfirmAsync(
            $"{actionName}: result ready",
            $"{produced.Summary}\n\nAdd it as a new Audio card linked to \"{Title}\"? The original recording is not changed.",
            "Add as new card");
        if (!keep)
        {
            await DiscardDerivedFileAsync(relativePath);
            Notifications.Publish(actionName, "Discarded; nothing was changed.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        await board.AddDerivedFileCardAsync(
            this,
            CanvasItemType.Audio,
            relativePath,
            produced.CardTitle,
            produced.LinkLabel,
            durationMs: (long)produced.Duration.TotalMilliseconds,
            mimeType: "audio/wav");
    }

    /// <summary>A new vault file next to this pad's files for a derived recording (enhanced, trimmed, cut).</summary>
    public string AllocateDerivedAudioFile(out string relativePath) => Vault.AllocateVaultFilePath(BoardId, ".wav", out relativePath);

    /// <summary>Deletes a derived file the user discarded (it was never attached to a card).</summary>
    public async Task DiscardDerivedFileAsync(string relativePath)
    {
        try
        {
            await Vault.DeleteManagedFileAsync(relativePath);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Could not delete discarded audio {Path}.", relativePath);
        }
    }

    private static string FormatSpan(TimeSpan span) => span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"m\:ss\.f");

    /// <summary>True when the tool exists and the card's file is on disk.</summary>
    private bool CanRunTool(object? port) => port is not null && HasFileOnDisk;

    private string ToolTipFor(object? port, string description) =>
        port is null ? "Not available: the audio tools are not installed in this build."
        : !HasFileOnDisk ? "Not available: the audio file is missing on disk."
        : description;

    protected override void OnDisposing()
    {
        _spectrumCts?.Cancel();
        _spectrumCts?.Dispose();
        _spectrumCts = null;
        StopMedia();
    }

    private void TogglePlayAudio()
    {
        if (IsPlayingAudio)
        {
            StopMedia();
            return;
        }

        string? path = ResolvedFilePath;
        if (string.IsNullOrWhiteSpace(path) || !HasFileOnDisk)
        {
            Notifications.Publish("Audio Missing", "The audio file could not be found on disk.", ToastSeverity.Warning, NotificationCategory.System, path);
            return;
        }

        try
        {
            StopMedia();
            var player = new MediaPlayer();
            player.MediaFailed += OnAudioMediaFailed;
            player.MediaEnded += OnAudioMediaEnded;
            player.Open(new Uri(path, UriKind.Absolute));
            player.Play();
            _audioPlayer = player;
            IsPlayingAudio = true;

            _audioProgressTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(80) };
            _audioProgressTimer.Tick += (_, _) => UpdateSpectrumProgress();
            _audioProgressTimer.Start();
        }
        catch (Exception ex)
        {
            StopMedia();
            Logger.LogWarning(ex, "Inline audio playback failed for {Path}.", path);
            Notifications.Publish(
                "Audio Playback Unavailable",
                "Unable to play this audio file inline. Try opening it in your default app.",
                ToastSeverity.Warning,
                NotificationCategory.System,
                ex.Message);
        }
    }

    private void UpdateSpectrumProgress()
    {
        if (_audioPlayer is null || SpectrumBars.Count == 0)
        {
            return;
        }

        double totalMs = _audioPlayer.NaturalDuration.HasTimeSpan
            ? _audioPlayer.NaturalDuration.TimeSpan.TotalMilliseconds
            : (Model.DurationMs ?? 0);
        if (totalMs <= 0)
        {
            return;
        }

        double ratio = Math.Clamp(_audioPlayer.Position.TotalMilliseconds / totalMs, 0.0, 1.0);
        int activeLimit = (int)Math.Round(ratio * SpectrumBars.Count);
        for (int i = 0; i < SpectrumBars.Count; i++)
        {
            SpectrumBars[i].IsActive = i < activeLimit;
        }
    }

    private void StartAsyncSpectrumLoad()
    {
        string? path = ResolvedFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        _spectrumCts?.Cancel();
        _spectrumCts?.Dispose();
        _spectrumCts = new CancellationTokenSource();
        CancellationToken ct = _spectrumCts.Token;

        _ = Task.Run(async () =>
        {
            IReadOnlyList<double> bars = AudioSpectrumBuilder.BuildSpectrum(Tools?.AudioCodec, path, AudioSpectrumBuilder.DefaultBarCount);
            if (ct.IsCancellationRequested || IsDisposed)
            {
                return;
            }

            try
            {
                await DeliveryBus.RunOnUiAsync(() =>
                {
                    if (ct.IsCancellationRequested || IsDisposed)
                    {
                        return;
                    }

                    SpectrumBars.Clear();
                    foreach (double h in bars)
                    {
                        SpectrumBars.Add(new SpectrumBarViewModel(h));
                    }
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignored when disposed.
            }
        }, ct);
    }

    private void OnAudioMediaFailed(object? sender, ExceptionEventArgs e)
    {
        Logger.LogWarning(e.ErrorException, "MediaPlayer failed for item {ItemId}.", Id);
        StopMedia();
        Notifications.Publish(
            "Audio Playback Failed",
            e.ErrorException?.Message ?? "The media file could not be decoded.",
            ToastSeverity.Warning,
            NotificationCategory.System);
    }

    private void OnAudioMediaEnded(object? sender, EventArgs e) => StopMedia();
}
