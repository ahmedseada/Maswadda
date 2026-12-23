using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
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
        if (SpectrumBars.Count == 0)
        {
            foreach (double height in AudioSpectrumBuilder.BuildSpectrum(null, AudioSpectrumBuilder.DefaultBarCount))
            {
                SpectrumBars.Add(new SpectrumBarViewModel(height));
            }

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
        actions.Add("audio.clean", "Clean Audio / Denoise (Idrak)", b.CleanPrimaryAudioCommand, ActionGroups.Ai, 10, Everywhere,
            toolTip: "RNNoise / Spectral voice cleanup & normalization", requiresAi: true);
        actions.Add("audio.exportMp3", "Export as MP3... (Idrak.Audio)", b.ExportPrimaryAudioAsMp3Command, ActionGroups.Ai, 20, Everywhere,
            toolTip: "Export audio clip as MP3 (Idrak.Audio)");
        actions.Add("audio.splitSilence", "Split by Silence into Cards", b.SplitPrimaryAudioBySilenceCommand, ActionGroups.Ai, 30, Everywhere,
            toolTip: "Split recording into sequential linked Audio cards at pauses (L2.15)", requiresAi: true);
    }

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
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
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
            IReadOnlyList<double> bars = AudioSpectrumBuilder.BuildSpectrum(path, AudioSpectrumBuilder.DefaultBarCount);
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
