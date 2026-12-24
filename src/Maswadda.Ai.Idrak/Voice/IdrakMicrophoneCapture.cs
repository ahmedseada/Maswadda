using System.Threading.Channels;
using Idrak.Audio.Abstractions;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// The microphone through Idrak's audio capture (<see cref="AudioCaptures.ForThisMachine"/>: Windows' waveIn on this
/// machine, through the system's mapper, which converts to the asked rate). Idrak opens the device and delivers the
/// blocks; this only hands them on as the 16-bit PCM bytes the voice pipeline and the recorder read.
/// </summary>
public sealed class IdrakMicrophoneCapture : IMicrophoneCapturePort
{
    private readonly ILogger<IdrakMicrophoneCapture> _logger;

    public IdrakMicrophoneCapture(ILogger<IdrakMicrophoneCapture> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public MicrophoneAvailability CheckAvailability()
    {
        IAudioCapture capture;
        try
        {
            capture = AudioCaptures.ForThisMachine();
        }
        catch (NotSupportedException e)
        {
            return MicrophoneAvailability.Unavailable(e.Message);
        }

        int devices = capture.Devices().Count(d => !d.IsDefault);
        return devices == 0
            ? MicrophoneAvailability.Unavailable("No microphone was found.")
            : new MicrophoneAvailability(true, devices);
    }

    /// <inheritdoc />
    public IMicrophoneStream Open(MicrophoneCaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        IAudioInput input;
        try
        {
            input = AudioCaptures.ForThisMachine().Open(new AudioCaptureOptions
            {
                SampleRate = options.SampleRate,
                Channels = options.Channels,
                BlockSeconds = options.BlockMilliseconds / 1000.0
            });
        }
        catch (NotSupportedException e)
        {
            throw new InvalidOperationException(e.Message, e);              // the port's "cannot open" with Idrak's reason
        }

        _logger.LogDebug("Microphone opened through Idrak ({Input}) at {Rate} Hz.", input.Description, input.SampleRate);
        return new MicrophoneStream(input);
    }

    // Idrak's blocks handed on as 16-bit PCM bytes until the stream is disposed.
    private sealed class MicrophoneStream : IMicrophoneStream
    {
        private readonly IAudioInput _input;
        private readonly CancellationTokenSource _stop = new();
        private readonly Channel<byte[]> _blocks = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        private readonly Task _pump;

        public MicrophoneStream(IAudioInput input)
        {
            _input = input;
            _pump = Task.Run(PumpAsync);
        }

        public int SampleRate => _input.SampleRate;

        public int Channels => _input.Channels;

        public ChannelReader<byte[]> Blocks => _blocks.Reader;

        private async Task PumpAsync()
        {
            try
            {
                await foreach (AudioData block in _input.ReadAsync(_stop.Token).ConfigureAwait(false))
                {
                    _blocks.Writer.TryWrite(block.TryGetSamples16(out ReadOnlyMemory<byte> pcm, out bool bigEndian) && !bigEndian
                        ? pcm.ToArray()
                        : IdrakAudioToolsService.ToPcm16(block));
                }

                _blocks.Writer.TryComplete();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _blocks.Writer.TryComplete(e);
            }
        }

        public void Dispose()
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            // Idrak gives what was heard before the cancellation first; the device closes after that.
            _stop.Cancel();
            try
            {
                _pump.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // The pump completes the channel with the fault itself.
            }

            _input.Dispose();
            _blocks.Writer.TryComplete();
        }
    }
}
