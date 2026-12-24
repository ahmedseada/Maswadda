using System.Runtime.CompilerServices;
using Idrak.Audio.Abstractions;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Ai;
using Maswadda.Tests.Ai;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Voice;

/// <summary>The microphone picker: the saved name goes to Idrak as the device's id; a missing one falls back and says so.</summary>
[Trait("Category", "Voice")]
public sealed class MicrophoneChoiceTests
{
    [Theory]
    [InlineData(null, null, false)]
    [InlineData("USB Headset", "1", false)]
    [InlineData("Unplugged Mic", null, true)]
    public void Open_UsesTheChosenMicrophone_OrTheDefaultAndTellsTheUser(string? saved, string? expectedDevice, bool told)
    {
        var capture = new FakeCapture();
        var notifications = new RecordingNotificationCenter();
        var microphone = new IdrakMicrophoneCapture(NullLogger<IdrakMicrophoneCapture>.Instance,
            new FakeSettingsService(AppSettings.Default with { MicrophoneName = saved }), notifications, () => capture);

        microphone.Open(MicrophoneCaptureOptions.Speech).Dispose();

        Assert.Equal(expectedDevice, Assert.Single(capture.Opened).Device);
        Assert.Equal(told, notifications.Published.Any(n => n == "Microphone Not Found"));
    }

    [Fact]
    public void Names_LeaveOutTheDefaultEntry() =>
        Assert.Equal(["Built-in", "USB Headset"], Microphone(new FakeCapture()).GetMicrophoneNames());

    [Fact]
    public async Task SettingsPage_ListsTheMicrophones_SavesTheChoice_AndKeepsAMissingOne()
    {
        var settings = new FakeSettingsService(AppSettings.Default with { MicrophoneName = "Unplugged Mic" });
        var vm = new SettingsViewModel(settings, new NoOpAiServices(), new FakeShellLauncher(), new InlineUiDeliveryBus(), new RecordingNotificationCenter(),
            NullLogger<SettingsViewModel>.Instance, microphones: Microphone(new FakeCapture()));

        vm.OpenAt(nameof(AppSettings.MicrophoneName));

        var row = Assert.IsType<ChoiceSettingRow>(vm.FindRow(nameof(AppSettings.MicrophoneName)));
        Assert.Equal(["Default microphone", "Built-in", "USB Headset", "Unplugged Mic (not connected)"], row.Options.Select(o => o.Label));
        Assert.Equal("Unplugged Mic", row.SelectedOption?.Value);

        Assert.True(await vm.SetValueAsync(nameof(AppSettings.MicrophoneName), "USB Headset"));
        Assert.Equal("USB Headset", settings.Current.MicrophoneName);
        Assert.True(await vm.SetValueAsync(nameof(AppSettings.MicrophoneName), string.Empty));
        Assert.Null(settings.Current.MicrophoneName);
    }

    private static IdrakMicrophoneCapture Microphone(IAudioCapture capture) =>
        new(NullLogger<IdrakMicrophoneCapture>.Instance, capture: () => capture);

    private sealed class FakeCapture : IAudioCapture
    {
        public List<AudioCaptureOptions> Opened { get; } = [];

        public string Name => "fake";

        public bool IsAvailable(out string reason)
        {
            reason = string.Empty;
            return true;
        }

        public IReadOnlyList<AudioInputDevice> Devices() =>
            [new("default", "the system's default input", true), new("0", "Built-in", false), new("1", "USB Headset", false)];

        public IAudioInput Open(AudioCaptureOptions options)
        {
            Opened.Add(options);
            return new SilentInput();
        }
    }

    private sealed class SilentInput : IAudioInput
    {
        public string Description => "fake";

        public int SampleRate => 16000;

        public int Channels => 1;

        public async IAsyncEnumerable<AudioData> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public void Dispose()
        {
        }
    }
}
