using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Media;

/// <summary>
/// Records voice notes: 16-bit 44.1 kHz mono PCM from the microphone (<see cref="IMicrophoneCapturePort"/>: Idrak's audio
/// capture, Maswadda.Ai.Idrak) streamed to a WAV file whose header is finished on stop.
/// When "Clean up the microphone while recording" (AppSettings.LiveMicCleanup) is on, every block runs through G's live cleanup (<see cref="ILiveAudioCleanupPort"/>,
/// S-B2) before it is written, and each block's level (<see cref="AudioLevelMeter"/>) is posted to the UI bus as a
/// <see cref="RecordingLevelMessage"/> for the recorder meter.
/// </summary>
public sealed class WavFileAudioRecorder : IAudioRecorderPort, IDisposable
{
    private const int BufferDurationMs = 100;

    private readonly IMicrophoneCapturePort _microphone;
    private readonly ILogger<WavFileAudioRecorder> _logger;
    private readonly IUiDeliveryBus? _uiBus;
    private readonly ILiveAudioCleanupPort? _cleanup;
    private readonly ISettingsService? _settings;
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    private IMicrophoneStream? _capture;
    private Task? _pump;
    private FileStream? _outputStream;
    private IPcmBlockProcessor? _cleaner;
    private long _totalPcmBytes;
    private long _lastProgressNotifyMs;
    private volatile bool _isRecording;
    private bool _disposed;

    public WavFileAudioRecorder(
        IMicrophoneCapturePort microphone,
        ILogger<WavFileAudioRecorder> logger,
        IUiDeliveryBus? uiBus = null,
        ILiveAudioCleanupPort? cleanup = null,
        ISettingsService? settings = null)
    {
        _microphone = microphone ?? throw new ArgumentNullException(nameof(microphone));
        _logger = logger;
        _uiBus = uiBus;
        _cleanup = cleanup;
        _settings = settings;
    }

    public bool IsRecording => _isRecording;

    public async Task StartRecordingAsync(string outputWavPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(outputWavPath))
        {
            throw new ArgumentException("Output WAV path cannot be empty.", nameof(outputWavPath));
        }

        await _stateLock.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRecording)
            {
                throw new InvalidOperationException("Audio recording is already in progress.");
            }

            string fullPath = Path.GetFullPath(outputWavPath);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            Interlocked.Exchange(ref _totalPcmBytes, 0);
            Interlocked.Exchange(ref _lastProgressNotifyMs, 0);
            _outputStream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 32_768, FileOptions.None);
            WavHeaderHelper.WriteHeaderPlaceholder(_outputStream);
            _cleaner = OpenCleaner();
            _capture = _microphone.Open(new MicrophoneCaptureOptions(WavHeaderHelper.SampleRate, WavHeaderHelper.Channels, BufferDurationMs));
            _pump = PumpAsync(_capture);

            _isRecording = true;
            _uiBus?.Post(new RecordingStateMessage(true, TimeSpan.Zero));
            _logger.LogInformation("Started microphone capture to {WavPath}{Cleanup}", fullPath, _cleaner is null ? string.Empty : $" (cleanup {_cleaner.Chain})");
        }
        catch
        {
            await CleanupSessionResourcesAsync();
            throw;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<long> StopRecordingAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _stateLock.WaitAsync(ct);
        try
        {
            if (!_isRecording)
            {
                return 0L;
            }

            await StopCaptureAsync();
            FlushCleaner();
            long totalPcm = FinalizeHeader();
            long durationMs = WavHeaderHelper.ComputeDurationMs(totalPcm);
            await CleanupSessionResourcesAsync();

            _isRecording = false;
            _uiBus?.Post(new RecordingStateMessage(false, TimeSpan.FromMilliseconds(durationMs)));
            _logger.LogInformation("Stopped microphone capture ({DurationMs} ms, {Bytes} PCM bytes)", durationMs, totalPcm);
            return durationMs;
        }
        catch (Exception ex)
        {
            _uiBus?.Post(new BackgroundFaultMessage("AudioRecording", "Failed while finalizing voice recording.", ex));
            await CleanupSessionResourcesAsync();
            _isRecording = false;
            throw;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stateLock.Wait();
        try
        {
            if (_isRecording)
            {
                StopCaptureAsync().GetAwaiter().GetResult();
                FlushCleaner();
                FinalizeHeader();
            }

            CleanupSessionResourcesAsync().GetAwaiter().GetResult();
            _isRecording = false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while disposing audio recorder.");
        }
        finally
        {
            _stateLock.Release();
            _stateLock.Dispose();
        }
    }

    private IPcmBlockProcessor? OpenCleaner()
    {
        // Settings > General > Audio "Clean up the microphone while recording" (and its optional advanced chain).
        if (_cleanup is null || _settings?.Current.LiveMicCleanup != true)
        {
            return null;
        }

        string? chain = string.IsNullOrWhiteSpace(_settings.Current.LiveMicCleanupChain) ? null : _settings.Current.LiveMicCleanupChain;
        AiResult<IPcmBlockProcessor> opened = _cleanup.Open(WavHeaderHelper.SampleRate, WavHeaderHelper.Channels, chain);
        if (!opened.IsSuccess)
        {
            _logger.LogInformation("Recording without live cleanup: {Reason}", opened.Message);
        }

        return opened.Value;
    }

    // Reads the microphone's blocks until the stream is disposed (it completes then, after the blocks already heard).
    private async Task PumpAsync(IMicrophoneStream capture)
    {
        try
        {
            await foreach (byte[] block in capture.Blocks.ReadAllAsync().ConfigureAwait(false))
            {
                OnBlock(block);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _uiBus?.Post(new BackgroundFaultMessage("AudioRecording", "Audio recording encountered a write error.", ex));
        }
    }

    // Closes the microphone and waits until every block it delivered is written.
    private async Task StopCaptureAsync()
    {
        _capture?.Dispose();
        if (_pump is not null)
        {
            await _pump.ConfigureAwait(false);
        }
    }

    // Runs for every block the microphone delivers.
    private void OnBlock(byte[] block)
    {
        AudioLevelReading level = AudioLevelMeter.Measure(block);
        byte[] toWrite = block;
        if (_cleaner is not null)
        {
            try
            {
                toWrite = _cleaner.Process(block);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Live cleanup failed; the rest of the voice note is recorded as is.");
                _cleaner.Dispose();
                _cleaner = null;
            }
        }

        Write(toWrite);
        long total = Interlocked.Read(ref _totalPcmBytes);
        long elapsedMs = WavHeaderHelper.ComputeDurationMs(total);
        _uiBus?.Post(new RecordingLevelMessage(level.RmsFraction, level.PeakFraction, level.IsClipping));
        if (elapsedMs - Interlocked.Read(ref _lastProgressNotifyMs) >= 200)
        {
            Interlocked.Exchange(ref _lastProgressNotifyMs, elapsedMs);
            _uiBus?.Post(new RecordingStateMessage(true, TimeSpan.FromMilliseconds(elapsedMs)));
        }
    }

    private void Write(byte[] pcm)
    {
        if (pcm.Length > 0 && _outputStream is not null)
        {
            _outputStream.Write(pcm, 0, pcm.Length);
            Interlocked.Add(ref _totalPcmBytes, pcm.Length);
        }
    }

    private void FlushCleaner()
    {
        if (_cleaner is null)
        {
            return;
        }

        try
        {
            Write(_cleaner.Flush());
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Live cleanup flush failed.");
        }
    }

    private long FinalizeHeader()
    {
        long totalPcm = Interlocked.Read(ref _totalPcmBytes);
        uint clamped = totalPcm > uint.MaxValue - WavHeaderHelper.HeaderSizeBytes
            ? uint.MaxValue - WavHeaderHelper.HeaderSizeBytes
            : (uint)totalPcm;
        if (_outputStream is not null)
        {
            WavHeaderHelper.UpdateHeaderDataSize(_outputStream, clamped);
        }

        return totalPcm;
    }

    private async Task CleanupSessionResourcesAsync()
    {
        _capture?.Dispose();
        _capture = null;
        _pump = null;
        _cleaner?.Dispose();
        _cleaner = null;
        if (_outputStream is not null)
        {
            await _outputStream.DisposeAsync();
            _outputStream = null;
        }
    }
}
