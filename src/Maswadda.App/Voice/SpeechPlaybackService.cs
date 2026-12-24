using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Voice;

/// <summary>A synthesized phrase ready to play: a WAV in the session's speech cache.</summary>
public sealed record SpeechClip(string FilePath, TimeSpan Duration, string Language, string Text);

/// <summary>
/// The one playback path of the voice experiences, one sound at a time. Text only read aloud (the quiz, "Read aloud") is spoken and played
/// by Idrak (<see cref="IReadAloudPort"/>). The narrated tour needs pause and resume, which Idrak's playback does not have,
/// and keeps each clip for its export: it synthesizes through L2.18's TTS port
/// (<see cref="ISpatialAudioWorkflowPort.SynthesizeSpeechAsync"/>, no second TTS path), moves the clip out of the pad's
/// vault into a per-session cache (so tours leave no audio cards or vault files behind), and plays it with a
/// <see cref="MediaPlayer"/> on the UI thread with pause, resume and stop.
/// </summary>
public sealed class SpeechPlaybackService : IDisposable
{
    private readonly ISpatialAudioWorkflowPort? _audio;
    private readonly IReadAloudPort? _readAloud;
    private readonly IVaultStorageService _vault;
    private readonly ILogger<SpeechPlaybackService> _logger;
    private readonly string _cacheFolder = Path.Combine(Path.GetTempPath(), "Maswadda", "speech", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private readonly Dictionary<string, SpeechClip> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _synthesisGate = new(1, 1);
    private MediaPlayer? _player;
    private TaskCompletionSource? _playback;
    private CancellationTokenSource? _reading;
    private bool _isPaused;

    public SpeechPlaybackService(ISpatialAudioWorkflowPort? audio, IVaultStorageService vault, ILogger<SpeechPlaybackService> logger, IReadAloudPort? readAloud = null)
    {
        _readAloud = readAloud;
        _audio = audio;
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsPaused => _isPaused;

    public bool IsPlaying => _playback is { Task.IsCompleted: false };

    /// <summary>A <see cref="ReadAloudAsync"/> is running (loading the voice, or heard).</summary>
    public bool IsReading => _reading is not null;

    /// <summary>Reads <paramref name="text"/> aloud (call on the UI thread); completes at the end, or when cancelled or stopped.</summary>
    public async Task<AiResult<string>> ReadAloudAsync(string text, string language, CancellationToken ct = default)
    {
        Stop();
        if (_readAloud is null)
        {
            return AiResult<string>.NotConfigured("Idrak (text-to-speech service)");
        }

        using var reading = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _reading = reading;
        try
        {
            return await _readAloud.SpeakAsync(text, language, reading.Token).ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                _reading = null;
            }
        }
    }

    /// <summary>Synthesizes <paramref name="text"/> in <paramref name="language"/> at <paramref name="rate"/> (cached for the session).</summary>
    public async Task<AiResult<SpeechClip>> PrepareAsync(Guid boardId, string text, string language, float rate, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AiResult<SpeechClip>.Fail("Nothing to read.");
        }

        if (_audio is null)
        {
            return AiResult<SpeechClip>.NotConfigured("Idrak (text-to-speech service)");
        }

        string key = CacheKey(text, language, rate);
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out SpeechClip? cached) && File.Exists(cached.FilePath))
            {
                return AiResult<SpeechClip>.Ok(cached);
            }
        }

        // One synthesis at a time: the voice may run on the CPU.
        await _synthesisGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AiResult<SpeechSynthesisResult> result = await _audio.SynthesizeSpeechAsync(boardId, text, language, rate, ct).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return new AiResult<SpeechClip>(result.Status, null, result.Message);
            }

            SpeechSynthesisResult tts = result.Value!;
            Directory.CreateDirectory(_cacheFolder);
            string target = Path.Combine(_cacheFolder, key + ".wav");
            string source = _vault.ResolveAbsolutePath(tts.VaultRelativePath);
            File.Copy(source, target, overwrite: true);
            try
            {
                await _vault.DeleteManagedFileAsync(tts.VaultRelativePath, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not remove the temporary TTS file {Path} from the vault.", tts.VaultRelativePath);
            }

            var clip = new SpeechClip(target, TimeSpan.FromMilliseconds(tts.DurationMs), language, text);
            lock (_cache)
            {
                _cache[key] = clip;
            }

            return AiResult<SpeechClip>.Ok(clip);
        }
        finally
        {
            _synthesisGate.Release();
        }
    }

    /// <summary>Plays <paramref name="clip"/> (must be called on the UI thread); completes at the end, or when cancelled or stopped.</summary>
    public Task PlayAsync(SpeechClip clip, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clip);
        Stop();
        _player ??= CreatePlayer();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _playback = tcs;
        _isPaused = false;
        _player.Open(new Uri(clip.FilePath, UriKind.Absolute));
        _player.Play();

        CancellationTokenRegistration registration = ct.Register(() => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(_playback, tcs))
            {
                Stop();
            }

            tcs.TrySetCanceled(ct);
        }));
        _ = tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        return tcs.Task;
    }

    public void Pause()
    {
        if (IsPlaying && !_isPaused)
        {
            _player?.Pause();
            _isPaused = true;
        }
    }

    public void Resume()
    {
        if (IsPlaying && _isPaused)
        {
            _player?.Play();
            _isPaused = false;
        }
    }

    /// <summary>Stops playback; a pending <see cref="PlayAsync"/> or <see cref="ReadAloudAsync"/> completes.</summary>
    public void Stop()
    {
        CancellationTokenSource? reading = _reading;
        _reading = null;
        reading?.Cancel();
        _isPaused = false;
        TaskCompletionSource? pending = _playback;
        _playback = null;
        if (_player is not null)
        {
            _player.Stop();
            _player.Close();
        }

        pending?.TrySetResult();
    }

    public void Dispose()
    {
        try
        {
            Stop();
        }
        catch (InvalidOperationException)
        {
            // The dispatcher is already shut down.
        }

        try
        {
            if (Directory.Exists(_cacheFolder))
            {
                Directory.Delete(_cacheFolder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not delete the speech cache {Folder}.", _cacheFolder);
        }

        _synthesisGate.Dispose();
    }

    private MediaPlayer CreatePlayer()
    {
        var player = new MediaPlayer();
        player.MediaEnded += (_, _) => Complete(null);
        player.MediaFailed += (_, e) => Complete(e.ErrorException);
        return player;
    }

    private void Complete(Exception? error)
    {
        TaskCompletionSource? pending = _playback;
        _playback = null;
        _isPaused = false;
        if (error is not null)
        {
            _logger.LogWarning(error, "Speech playback failed.");
        }

        pending?.TrySetResult();
    }

    private static string CacheKey(string text, string language, float rate)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{language}|{rate:0.00}|{text}"));
        return Convert.ToHexString(hash, 0, 12).ToLowerInvariant();
    }
}
