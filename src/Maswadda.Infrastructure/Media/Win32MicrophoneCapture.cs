using System.Threading.Channels;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Media;

/// <summary>
/// Streams the default microphone for voice input on the shared <see cref="Win32WaveInCapture"/> loop: 16 kHz mono when
/// the device (through the Windows wave mapper) accepts it, else 48 or 44.1 kHz; the voice pipeline handles any rate.
/// </summary>
public sealed class Win32MicrophoneCapture : IMicrophoneCapturePort
{
    private readonly ILogger<Win32MicrophoneCapture> _logger;

    public Win32MicrophoneCapture(ILogger<Win32MicrophoneCapture> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public MicrophoneAvailability CheckAvailability()
    {
        if (!OperatingSystem.IsWindows())
        {
            return MicrophoneAvailability.Unavailable("Voice input needs Windows microphone capture.");
        }

        uint devices = Win32WaveInCapture.DeviceCount;
        return devices == 0
            ? MicrophoneAvailability.Unavailable("No microphone was found.")
            : new MicrophoneAvailability(true, (int)devices);
    }

    /// <inheritdoc />
    public IMicrophoneStream Open(MicrophoneCaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var stream = new MicrophoneStream(options.Channels);
        int[] rates = options.SampleRate is 48_000 or 44_100
            ? [options.SampleRate]
            : [options.SampleRate, 48_000, 44_100];
        stream.Attach(Win32WaveInCapture.Start(
            rates,
            options.Channels,
            options.BlockMilliseconds,
            bufferCount: 8,
            stream.OnBlock,
            stream.OnFault,
            _logger));
        _logger.LogDebug("Microphone opened at {Rate} Hz for voice input.", stream.SampleRate);
        return stream;
    }

    private sealed class MicrophoneStream(int channels) : IMicrophoneStream
    {
        private readonly Channel<byte[]> _blocks = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true
        });

        private Win32WaveInCapture? _capture;

        public int SampleRate { get; private set; } = 16_000;

        public int Channels { get; } = channels;

        public ChannelReader<byte[]> Blocks => _blocks.Reader;

        public void Attach(Win32WaveInCapture capture)
        {
            _capture = capture;
            SampleRate = capture.SampleRate;
        }

        public void OnBlock(byte[] block) => _blocks.Writer.TryWrite(block);

        public void OnFault(Exception error) => _blocks.Writer.TryComplete(error);

        public void Dispose()
        {
            Interlocked.Exchange(ref _capture, null)?.Stop();
            _blocks.Writer.TryComplete();
        }
    }
}
