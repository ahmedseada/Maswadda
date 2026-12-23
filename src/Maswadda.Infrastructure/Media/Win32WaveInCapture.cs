using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Media;

/// <summary>
/// The one Win32 <c>winmm.dll</c> waveIn capture loop: opens the default input device for 16-bit PCM, keeps a ring of
/// pinned buffers queued, and hands every filled block (a fresh copy) to a callback on a background thread. Voice notes
/// (<see cref="Win32WaveAudioRecorder"/>) and voice input (<see cref="Win32MicrophoneCapture"/>) both run on it.
/// </summary>
internal sealed class Win32WaveInCapture : IDisposable
{
    private const uint WaveMapper = unchecked((uint)-1);
    private const uint CallbackFunction = 0x0003_0000u;
    private const ushort WaveFormatPcm = 1;
    private const uint MmWimData = 0x3C0u;
    private const uint MmSysErrNoError = 0u;

    private readonly Action<byte[]> _onBlock;
    private readonly Action<Exception>? _onFault;
    private readonly ILogger _logger;
    private readonly Channel<int> _completedBuffers = Channel.CreateUnbounded<int>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    private IntPtr _handle;
    private BufferSlot[]? _buffers;
    private WaveInProc? _callback;
    private Task? _loop;
    private volatile bool _stopping;
    private int _stopped;

    private Win32WaveInCapture(int sampleRate, int channels, Action<byte[]> onBlock, Action<Exception>? onFault, ILogger logger)
    {
        SampleRate = sampleRate;
        Channels = channels;
        _onBlock = onBlock;
        _onFault = onFault;
        _logger = logger;
    }

    public int SampleRate { get; }

    public int Channels { get; }

    public int BlockAlign => Channels * 2;

    public int ByteRate => SampleRate * BlockAlign;

    /// <summary>Number of input devices Windows reports (0 when none, or off Windows).</summary>
    public static uint DeviceCount => OperatingSystem.IsWindows() ? NativeMethods.waveInGetNumDevs() : 0u;

    /// <summary>
    /// Opens the default input device at the first of <paramref name="sampleRates"/> it accepts and starts capturing.
    /// Throws <see cref="InvalidOperationException"/> with a plain reason when it cannot.
    /// </summary>
    public static Win32WaveInCapture Start(
        IReadOnlyList<int> sampleRates,
        int channels,
        int blockMilliseconds,
        int bufferCount,
        Action<byte[]> onBlock,
        Action<Exception>? onFault,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Microphone capture uses Windows waveIn and only runs on Windows.");
        }

        if (NativeMethods.waveInGetNumDevs() == 0)
        {
            throw new InvalidOperationException("No microphone input device is available.");
        }

        uint lastError = 0;
        foreach (int rate in sampleRates)
        {
            var capture = new Win32WaveInCapture(rate, channels, onBlock, onFault, logger);
            uint error = capture.TryOpen(blockMilliseconds, bufferCount);
            if (error == MmSysErrNoError)
            {
                return capture;
            }

            lastError = error;
            capture.Dispose();
        }

        throw new InvalidOperationException($"The microphone could not be opened (WinMM error {lastError}).");
    }

    /// <summary>Stops capturing, delivers the blocks still queued, and closes the device.</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        _stopping = true;
        if (_handle != IntPtr.Zero)
        {
            uint stop = NativeMethods.waveInStop(_handle);
            uint reset = NativeMethods.waveInReset(_handle);
            if (stop != MmSysErrNoError || reset != MmSysErrNoError)
            {
                _logger.LogDebug("waveInStop/Reset returned {Stop}/{Reset}.", stop, reset);
            }
        }

        _completedBuffers.Writer.TryComplete();
        try
        {
            _loop?.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Capture loop ended with an error.");
        }

        ReleaseNative();
    }

    public void Dispose() => Stop();

    private uint TryOpen(int blockMilliseconds, int bufferCount)
    {
        _callback = OnWaveInCallback;
        var format = new NativeMethods.WAVEFORMATEX
        {
            wFormatTag = WaveFormatPcm,
            nChannels = (ushort)Channels,
            nSamplesPerSec = (uint)SampleRate,
            nAvgBytesPerSec = (uint)ByteRate,
            nBlockAlign = (ushort)BlockAlign,
            wBitsPerSample = 16,
            cbSize = 0
        };

        uint open = NativeMethods.waveInOpen(out _handle, WaveMapper, ref format, _callback, IntPtr.Zero, CallbackFunction);
        if (open != MmSysErrNoError || _handle == IntPtr.Zero)
        {
            _handle = IntPtr.Zero;
            return open == MmSysErrNoError ? 1u : open;
        }

        int bytesPerBuffer = ByteRate * Math.Max(10, blockMilliseconds) / 1000;
        bytesPerBuffer -= bytesPerBuffer % BlockAlign;
        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.WAVEHDR>();
        _buffers = new BufferSlot[Math.Max(2, bufferCount)];
        for (int i = 0; i < _buffers.Length; i++)
        {
            byte[] data = new byte[bytesPerBuffer];
            GCHandle dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
            var header = new NativeMethods.WAVEHDR
            {
                lpData = dataHandle.AddrOfPinnedObject(),
                dwBufferLength = (uint)data.Length,
                dwUser = i
            };

            GCHandle headerHandle = GCHandle.Alloc(header, GCHandleType.Pinned);
            _buffers[i] = new BufferSlot(data, dataHandle, headerHandle);
            IntPtr headerPtr = headerHandle.AddrOfPinnedObject();
            uint prepare = NativeMethods.waveInPrepareHeader(_handle, headerPtr, headerSize);
            if (prepare != MmSysErrNoError)
            {
                return prepare;
            }

            _buffers[i].IsPrepared = true;
            uint add = NativeMethods.waveInAddBuffer(_handle, headerPtr, headerSize);
            if (add != MmSysErrNoError)
            {
                return add;
            }
        }

        _loop = Task.Run(DeliverLoopAsync);
        return NativeMethods.waveInStart(_handle);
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
            _completedBuffers.Writer.TryWrite(header.dwUser.ToInt32());
        }
        catch
        {
            // Never let a managed exception cross back into winmm.dll's thread.
        }
    }

    private async Task DeliverLoopAsync()
    {
        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.WAVEHDR>();
        ChannelReader<int> reader = _completedBuffers.Reader;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out int index))
                {
                    if (_buffers is null || index < 0 || index >= _buffers.Length)
                    {
                        continue;
                    }

                    BufferSlot slot = _buffers[index];
                    IntPtr headerPtr = slot.HeaderHandle.AddrOfPinnedObject();
                    NativeMethods.WAVEHDR header = Marshal.PtrToStructure<NativeMethods.WAVEHDR>(headerPtr);
                    int recorded = (int)Math.Min(header.dwBytesRecorded, (uint)slot.Data.Length);
                    if (recorded > 0)
                    {
                        _onBlock(slot.Data.AsSpan(0, recorded).ToArray());
                    }

                    if (!_stopping && _handle != IntPtr.Zero)
                    {
                        header.dwBytesRecorded = 0;
                        Marshal.StructureToPtr(header, headerPtr, fDeleteOld: false);
                        uint requeue = NativeMethods.waveInAddBuffer(_handle, headerPtr, headerSize);
                        if (requeue != MmSysErrNoError && !_stopping)
                        {
                            _logger.LogWarning("waveInAddBuffer returned error code {ErrorCode}", requeue);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Microphone capture loop failed.");
            _onFault?.Invoke(ex);
        }
    }

    private void ReleaseNative()
    {
        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.WAVEHDR>();
        if (_buffers is not null)
        {
            foreach (BufferSlot slot in _buffers)
            {
                if (slot.IsPrepared && _handle != IntPtr.Zero && slot.HeaderHandle.IsAllocated)
                {
                    NativeMethods.waveInUnprepareHeader(_handle, slot.HeaderHandle.AddrOfPinnedObject(), headerSize);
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

        if (_handle != IntPtr.Zero)
        {
            NativeMethods.waveInClose(_handle);
            _handle = IntPtr.Zero;
        }

        _callback = null;
    }

    private sealed class BufferSlot(byte[] data, GCHandle dataHandle, GCHandle headerHandle)
    {
        public byte[] Data { get; } = data;
        public GCHandle DataHandle { get; } = dataHandle;
        public GCHandle HeaderHandle { get; } = headerHandle;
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
        public static extern uint waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, WaveInProc dwCallback, IntPtr dwInstance, uint fdwOpen);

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
