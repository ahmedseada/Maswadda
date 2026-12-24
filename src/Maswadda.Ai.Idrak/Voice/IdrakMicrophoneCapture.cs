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
    private readonly ISettingsService? _settings;
    private readonly INotificationCenter? _notifications;
    private readonly Func<IAudioCapture> _capture;

    /// <param name="capture">Where captures come from: Idrak's choice for this machine when null (tests give another).</param>
    public IdrakMicrophoneCapture(
        ILogger<IdrakMicrophoneCapture> logger,
        ISettingsService? settings = null,
        INotificationCenter? notifications = null,
        Func<IAudioCapture>? capture = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _settings = settings;
        _notifications = notifications;
        _capture = capture ?? AudioCaptures.ForThisMachine;
    }

    /// <inheritdoc />
    public MicrophoneAvailability CheckAvailability()
    {
        IAudioCapture capture;
        try
        {
            capture = _capture();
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
    public IReadOnlyList<string> GetMicrophoneNames()
    {
        try
        {
            return [.. _capture().Devices().Where(d => !d.IsDefault).Select(d => d.Name)];
        }
        catch (NotSupportedException)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public IMicrophoneStream Open(MicrophoneCaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        IAudioInput input;
        try
        {
            IAudioCapture capture = _capture();
            input = capture.Open(new AudioCaptureOptions
            {
                Device = ChosenDevice(capture),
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

    // The id of the microphone chosen in Settings; null (Idrak's default input) when none is chosen or it is not connected.
    // The name is what is saved: Windows numbers the devices again when one is plugged in or out.
    private string? ChosenDevice(IAudioCapture capture)
    {
        string? name = _settings?.Current.MicrophoneName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (capture.Devices().FirstOrDefault(d => !d.IsDefault && d.Name == name) is { } device)
        {
            return device.Id;
        }

        _logger.LogInformation("The chosen microphone is not connected; the default one is used.");
        _notifications?.Publish(
            "Microphone Not Found",
            $"\"{name}\" is not connected, so the default microphone is used. Choose another in Settings › General › Audio.",
            ToastSeverity.Warning,
            NotificationCategory.System);
        return null;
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
