using System.Runtime.InteropServices;
using System.Threading.Channels;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Media;

/// <summary>
/// Captures 16-bit 44.1 kHz mono PCM audio to a WAV file using Win32 <c>winmm.dll</c> waveIn APIs.
/// </summary>
public sealed class Win32WaveAudioRecorder : IAudioRecorderPort, IDisposable
{
    private const int BufferCount = 4;
    private const int BufferDurationMs = 100;
    private const uint WaveMapper = unchecked((uint)-1);
    private const uint CallbackFunction = 0x0003_0000u;
    private const ushort WaveFormatPcm = 1;
    private const uint MmWimData = 0x3C0u;
    private const uint MmSysErrNoError = 0u;

    private readonly ILogger<Win32WaveAudioRecorder> _logger;
    private readonly IUiDeliveryBus? _uiBus;
    private readonly ISettingsService? _settings;
    private readonly ILiveAudioCleanupPort? _liveCleanup;
    private IPcmBlockProcessor? _cleanupProcessor;
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    private IntPtr _waveInHandle;
    private FileStream? _outputStream;
    private AudioBufferSlot[]? _buffers;
    private WaveInProc? _callbackDelegate;
    private Channel<int>? _completedBuffers;
    private Task? _writerTask;
    private long _totalPcmBytes;
    private long _lastProgressNotifyMs;
    private volatile bool _isRecording;
    private volatile bool _isStopping;
    private bool _disposed;

    public Win32WaveAudioRecorder(
        ILogger<Win32WaveAudioRecorder> logger,
        IUiDeliveryBus? uiBus = null,
        ISettingsService? settings = null,
        ILiveAudioCleanupPort? liveCleanup = null)
    {
        _logger = logger;
        _uiBus = uiBus;
        _settings = settings;
        _liveCleanup = liveCleanup;
    }

    /// <summary>Settings › General › "Clean up the microphone while recording": opens the live cleanup chain, or null.</summary>
    private IPcmBlockProcessor? OpenLiveCleanup()
    {
        if (_liveCleanup is null || _settings?.Current.LiveMicCleanup != true)
        {
            return null;
        }

        string? chain = string.IsNullOrWhiteSpace(_settings.Current.LiveMicCleanupChain) ? null : _settings.Current.LiveMicCleanupChain;
        AiResult<IPcmBlockProcessor> opened = _liveCleanup.Open(WavHeaderHelper.SampleRate, WavHeaderHelper.Channels, chain);
        if (!opened.IsSuccess || opened.Value is null)
        {
            _logger.LogWarning("Live microphone cleanup unavailable, recording raw audio: {Reason}", opened.Message);
            return null;
        }

        return opened.Value;
    }

    private void WritePcm(ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length == 0 || _outputStream is null)
        {
            return;
        }

        _outputStream.Write(pcm);
        Interlocked.Add(ref _totalPcmBytes, pcm.Length);
    }

    /// <summary>Writes what the cleanup stages still hold, then releases them.</summary>
    private void FlushLiveCleanup()
    {
        IPcmBlockProcessor? processor = Interlocked.Exchange(ref _cleanupProcessor, null);
        if (processor is null)
        {
            return;
        }

        try
        {
            WritePcm(processor.Flush());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Live microphone cleanup failed to flush.");
        }
        finally
        {
            processor.Dispose();
        }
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

            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Win32 waveIn recording is only supported on Windows.");
            }

            uint deviceCount = NativeMethods.waveInGetNumDevs();
            if (deviceCount == 0)
            {
                throw new InvalidOperationException("No microphone input device is available.");
            }

            string fullPath = Path.GetFullPath(outputWavPath);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _cleanupProcessor = OpenLiveCleanup();
            InitializeCaptureSession(fullPath);
            _isRecording = true;
            _uiBus?.Post(new RecordingStateMessage(true, TimeSpan.Zero));
            _logger.LogInformation("Started microphone capture to {WavPath}", fullPath);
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

            _isStopping = true;

            if (_waveInHandle != IntPtr.Zero)
            {
                uint stopResult = NativeMethods.waveInStop(_waveInHandle);
                if (stopResult != MmSysErrNoError)
                {
                    _logger.LogWarning("waveInStop returned error code {ErrorCode}", stopResult);
                }

                uint resetResult = NativeMethods.waveInReset(_waveInHandle);
                if (resetResult != MmSysErrNoError)
                {
                    _logger.LogWarning("waveInReset returned error code {ErrorCode}", resetResult);
                }
            }

            _completedBuffers?.Writer.TryComplete();
            if (_writerTask is not null)
            {
                await _writerTask;
            }

            FlushLiveCleanup();
            long totalPcm = Interlocked.Read(ref _totalPcmBytes);
            uint clampedDataBytes = totalPcm > uint.MaxValue - WavHeaderHelper.HeaderSizeBytes
                ? uint.MaxValue - WavHeaderHelper.HeaderSizeBytes
                : (uint)totalPcm;

            if (_outputStream is not null)
            {
                WavHeaderHelper.UpdateHeaderDataSize(_outputStream, clampedDataBytes);
            }

            long durationMs = WavHeaderHelper.ComputeDurationMs(totalPcm);
            await CleanupSessionResourcesAsync();

            _isRecording = false;
            _isStopping = false;
            _uiBus?.Post(new RecordingStateMessage(false, TimeSpan.FromMilliseconds(durationMs)));
            _logger.LogInformation("Stopped microphone capture ({DurationMs} ms, {Bytes} PCM bytes)",
                durationMs, totalPcm);

            return durationMs;
        }
        catch (Exception ex)
        {
            _uiBus?.Post(new BackgroundFaultMessage("AudioRecording", "Failed while finalizing voice recording.", ex));
            await CleanupSessionResourcesAsync();
            _isRecording = false;
            _isStopping = false;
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
            if (_isRecording && _waveInHandle != IntPtr.Zero)
            {
                _isStopping = true;
                NativeMethods.waveInStop(_waveInHandle);
                NativeMethods.waveInReset(_waveInHandle);
            }

            _completedBuffers?.Writer.TryComplete();
            _writerTask?.GetAwaiter().GetResult();
            FlushLiveCleanup();

            if (_outputStream is not null && _isRecording)
            {
                long totalPcm = Interlocked.Read(ref _totalPcmBytes);
                uint clamped = totalPcm > uint.MaxValue - WavHeaderHelper.HeaderSizeBytes
                    ? uint.MaxValue - WavHeaderHelper.HeaderSizeBytes
                    : (uint)totalPcm;
                WavHeaderHelper.UpdateHeaderDataSize(_outputStream, clamped);
            }

            CleanupSessionResourcesAsync().GetAwaiter().GetResult();
            _isRecording = false;
            _isStopping = false;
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

    private void InitializeCaptureSession(string outputWavPath)
    {
        _isStopping = false;
        Interlocked.Exchange(ref _totalPcmBytes, 0);
        Interlocked.Exchange(ref _lastProgressNotifyMs, 0);

        _outputStream = new FileStream(
            outputWavPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 32_768,
            FileOptions.None);
        WavHeaderHelper.WriteHeaderPlaceholder(_outputStream);

        _completedBuffers = Channel.CreateUnbounded<int>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        _callbackDelegate = OnWaveInCallback;

        NativeMethods.WAVEFORMATEX format = new()
        {
            wFormatTag = WaveFormatPcm,
            nChannels = (ushort)WavHeaderHelper.Channels,
            nSamplesPerSec = WavHeaderHelper.SampleRate,
            nAvgBytesPerSec = (uint)WavHeaderHelper.ByteRate,
            nBlockAlign = (ushort)WavHeaderHelper.BlockAlign,
            wBitsPerSample = (ushort)WavHeaderHelper.BitsPerSample,
            cbSize = 0
        };

        uint openResult = NativeMethods.waveInOpen(
            out _waveInHandle,
            WaveMapper,
            ref format,
            _callbackDelegate,
            IntPtr.Zero,
            CallbackFunction);

        if (openResult != MmSysErrNoError || _waveInHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Failed to open microphone input device (WinMM error {openResult}).");
        }

        int bytesPerBuffer = (WavHeaderHelper.ByteRate * BufferDurationMs) / 1000;
        bytesPerBuffer -= bytesPerBuffer % WavHeaderHelper.BlockAlign;

        _buffers = new AudioBufferSlot[BufferCount];
        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.WAVEHDR>();

        for (int i = 0; i < BufferCount; i++)
        {
            byte[] data = new byte[bytesPerBuffer];
            GCHandle dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);

            NativeMethods.WAVEHDR header = new()
            {
                lpData = dataHandle.AddrOfPinnedObject(),
                dwBufferLength = (uint)data.Length,
                dwBytesRecorded = 0,
                dwUser = (IntPtr)i,
                dwFlags = 0,
                dwLoops = 0,
                lpNext = IntPtr.Zero,
                reserved = IntPtr.Zero
            };

            GCHandle headerHandle = GCHandle.Alloc(header, GCHandleType.Pinned);
            _buffers[i] = new AudioBufferSlot(data, dataHandle, headerHandle);

            IntPtr headerPtr = headerHandle.AddrOfPinnedObject();
            uint prepareResult = NativeMethods.waveInPrepareHeader(_waveInHandle, headerPtr, headerSize);
            if (prepareResult != MmSysErrNoError)
            {
                throw new InvalidOperationException($"Failed to prepare audio buffer (WinMM error {prepareResult}).");
            }

            _buffers[i].IsPrepared = true;

            uint addResult = NativeMethods.waveInAddBuffer(_waveInHandle, headerPtr, headerSize);
            if (addResult != MmSysErrNoError)
            {
                throw new InvalidOperationException($"Failed to queue audio buffer (WinMM error {addResult}).");
            }
        }

        _writerTask = Task.Run(ProcessCompletedBuffersAsync);

        uint startResult = NativeMethods.waveInStart(_waveInHandle);
        if (startResult != MmSysErrNoError)
        {
            throw new InvalidOperationException($"Failed to start audio capture (WinMM error {startResult}).");
        }
    }

    private void OnWaveInCallback(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
    {
        if (uMsg != MmWimData || dwParam1 == IntPtr.Zero)
        {
            return;
        }

        try
        {
            NativeMethods.WAVEHDR header = Marshal.PtrToStructure<NativeMethods.WAVEHDR>(dwParam1);
            int bufferIndex = header.dwUser.ToInt32();
            _completedBuffers?.Writer.TryWrite(bufferIndex);
        }
        catch
        {
            // Never allow managed exceptions to cross back into native winmm.dll threads.
        }
    }

    private async Task ProcessCompletedBuffersAsync()
    {
        ChannelReader<int>? reader = _completedBuffers?.Reader;
        if (reader is null)
        {
            return;
        }

        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.WAVEHDR>();

        try
        {
            while (await reader.WaitToReadAsync())
            {
                while (reader.TryRead(out int index))
                {
                    if (_buffers is null || index < 0 || index >= _buffers.Length)
                    {
                        continue;
                    }

                    AudioBufferSlot slot = _buffers[index];
                    IntPtr headerPtr = slot.HeaderHandle.AddrOfPinnedObject();
                    NativeMethods.WAVEHDR header = Marshal.PtrToStructure<NativeMethods.WAVEHDR>(headerPtr);

                    int bytesRecorded = (int)Math.Min(header.dwBytesRecorded, (uint)slot.Data.Length);
                    if (bytesRecorded > 0 && _outputStream is not null)
                    {
                        ReadOnlySpan<byte> raw = slot.Data.AsSpan(0, bytesRecorded);
                        IPcmBlockProcessor? cleanup = _cleanupProcessor;
                        if (cleanup is not null)
                        {
                            try
                            {
                                WritePcm(cleanup.Process(raw));
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, "Live microphone cleanup failed; continuing with raw audio.");
                                Interlocked.Exchange(ref _cleanupProcessor, null)?.Dispose();
                                WritePcm(raw);
                            }
                        }
                        else
                        {
                            WritePcm(raw);
                        }

                        long total = Interlocked.Read(ref _totalPcmBytes);

                        long elapsedMs = WavHeaderHelper.ComputeDurationMs(total);
                        long prevMs = Interlocked.Read(ref _lastProgressNotifyMs);
                        if (elapsedMs - prevMs >= 200)
                        {
                            Interlocked.Exchange(ref _lastProgressNotifyMs, elapsedMs);
                            _uiBus?.Post(new RecordingStateMessage(true, TimeSpan.FromMilliseconds(elapsedMs)));
                        }
                    }

                    if (!_isStopping && _waveInHandle != IntPtr.Zero)
                    {
                        header.dwBytesRecorded = 0;
                        Marshal.StructureToPtr(header, headerPtr, fDeleteOld: false);
                        uint requeueResult = NativeMethods.waveInAddBuffer(_waveInHandle, headerPtr, headerSize);
                        if (requeueResult != MmSysErrNoError && !_isStopping)
                        {
                            _logger.LogWarning("waveInAddBuffer returned error code {ErrorCode}", requeueResult);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected failure in audio capture writer loop.");
            _uiBus?.Post(new BackgroundFaultMessage("AudioRecording", "Audio recording encountered a write error.", ex));
        }
    }

    private async Task CleanupSessionResourcesAsync()
    {
        Interlocked.Exchange(ref _cleanupProcessor, null)?.Dispose();
        if (_completedBuffers is not null)
        {
            _completedBuffers.Writer.TryComplete();
        }

        if (_writerTask is not null)
        {
            try
            {
                await _writerTask;
            }
            catch
            {
                // Logged inside writer loop.
            }

            _writerTask = null;
        }

        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.WAVEHDR>();

        if (_buffers is not null)
        {
            foreach (AudioBufferSlot slot in _buffers)
            {
                if (slot.IsPrepared && _waveInHandle != IntPtr.Zero && slot.HeaderHandle.IsAllocated)
                {
                    NativeMethods.waveInUnprepareHeader(_waveInHandle, slot.HeaderHandle.AddrOfPinnedObject(), headerSize);
                }

                if (slot.HeaderHandle.IsAllocated)
                {
                    slot.HeaderHandle.Free();
                }

                if (slot.DataHandle.IsAllocated)
                {
                    slot.DataHandle.Free();
                }
            }

            _buffers = null;
        }

        if (_waveInHandle != IntPtr.Zero)
        {
            NativeMethods.waveInClose(_waveInHandle);
            _waveInHandle = IntPtr.Zero;
        }

        if (_outputStream is not null)
        {
            await _outputStream.DisposeAsync();
            _outputStream = null;
        }

        _completedBuffers = null;
        _callbackDelegate = null;
    }

    private sealed class AudioBufferSlot
    {
        public AudioBufferSlot(byte[] data, GCHandle dataHandle, GCHandle headerHandle)
        {
            Data = data;
            DataHandle = dataHandle;
            HeaderHandle = headerHandle;
        }

        public byte[] Data { get; }
        public GCHandle DataHandle { get; }
        public GCHandle HeaderHandle { get; }
        public bool IsPrepared { get; set; }
    }

    private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        public static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll")]
        public static extern uint waveInOpen(
            out IntPtr phwi,
            uint uDeviceID,
            ref WAVEFORMATEX pwfx,
            WaveInProc dwCallback,
            IntPtr dwInstance,
            uint fdwOpen);

        [DllImport("winmm.dll")]
        public static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        public static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        public static extern uint waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        public static extern uint waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        public static extern uint waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        public static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        public static extern uint waveInClose(IntPtr hwi);
    }
}
