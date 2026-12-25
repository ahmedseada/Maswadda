using System.Reflection;
using System.Windows.Threading;
using Maswadda.Ai.Idrak;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Tests.Ai;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>
/// Switching the elements toolbar or AI froze the window for seconds: everything that follows a setting ran on the window's
/// thread, and for any setting Idrak was asked about every installed model again.
/// </summary>
[Trait("Category", "Presentation")]
public sealed class SettingsSwitchTests
{
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("toolbar layout")]
    [InlineData("AI on")]
    public void TheWindowAnswers_WhileWhatFollowsASwitchIsSlow(string what) => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool answeredInTime = false;
        h.Settings.SettingsChanged += _ =>
        {
            started.TrySetResult();
            answeredInTime = release.Wait(GiveUp); // only the window's thread releases it
        };

        Task switching = what == "AI on"
            ? ((ToggleSettingRow)h.Main.Settings.FindRow(nameof(AppSettings.EnableAiFeatures))!).SetValueAsync(true)
            : ((AsyncRelayCommand)h.Main.ToggleElementsToolbarLayoutCommand).ExecuteAsync(null);
        await started.Task;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        release.Set();
        await switching;

        Assert.True(answeredInTime);
    });

    [Fact]
    public async Task SettingsChanged_IsRaisedInTheOrderOfTheSaves_AndBeforeASaveEnds()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        var seen = new List<double>();
        h.Settings.SettingsChanged += s =>
        {
            Thread.Sleep(s.GridSize < 11 ? 100 : 0);
            seen.Add(s.GridSize);
        };

        await Task.WhenAll(Enumerable.Range(10, 5).Select(n => h.Settings.SaveAsync(h.Settings.Current with { GridSize = n })));

        Assert.Equal([10d, 11d, 12d, 13d, 14d], seen);
    }

    [Fact]
    public void TheModelsPanel_ReadsAwayFromTheWindow_OnlyWhenShown_AndOnlyForAiSettings() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        IAiModelSetupPort setup = DispatchProxy.Create<IAiModelSetupPort, CountingSetup>();
        var counting = (CountingSetup)(object)setup;
        using var vm = new AiModelsSetupViewModel(setup, h.Settings, h.Bus, h.Main.Notifications);

        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = true });
        Assert.Equal(0, counting.Readings); // hidden

        vm.IsShown = true;
        await vm.RefreshAsync();
        int shown = counting.Readings;
        Assert.InRange(shown, 1, 2);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, counting.Threads);

        await ((AsyncRelayCommand)h.Main.ToggleElementsToolbarLayoutCommand).ExecuteAsync(null);
        await h.Settings.SaveAsync(h.Settings.Current with { Theme = AppTheme.Dracula });
        Assert.Equal(shown, counting.Readings);

        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = false });
        await vm.RefreshAsync();
        Assert.True(counting.Readings > shown);
        Assert.StartsWith("AI is off", vm.AiStateText, StringComparison.Ordinal);
    });

    [Fact]
    public async Task TheModels_AreAnnouncedAsChanged_ForAiSettingsOnly()
    {
        var settings = new FakeSettingsService(AppSettings.Default);
        using var locator = new IdrakModelLocator(settings, NullLogger<IdrakModelLocator>.Instance, new IdrakAiOptions { SearchIdrakCaches = false }, new FakeArchitectureCatalog());
        int changes = 0;
        locator.ModelsChanged += () => changes++;

        await settings.SaveAsync(settings.Current with { ElementsToolbarLayout = ElementsToolbarLayout.Grouped });
        Assert.Equal(0, changes);

        await settings.SaveAsync(settings.Current with { EnableAiFeatures = true });
        await settings.SaveAsync(settings.Current with { EnableImageAndPdfOcr = false });
        await settings.SaveAsync(settings.Current with { AiDevice = "cpu" });
        Assert.Equal(3, changes);
    }

    [Fact]
    public async Task WhetherAiCanRun_IsAnsweredAtOnce_AndAnnouncedWhenItIsKnown()
    {
        using var release = new ManualResetEventSlim();
        var readiness = new SlowReadiness(release);
        using var capabilities = new IdrakCapabilitiesService(readiness, NullLogger<IdrakCapabilitiesService>.Instance);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        capabilities.Changed += changed.SetResult;

        Assert.False(capabilities.IsConfigured);
        release.Set();
        await changed.Task.WaitAsync(GiveUp);
        Assert.True(capabilities.IsConfigured);
        Assert.True(readiness.AnsweredInTime);
    }

    [Fact]
    public void TheVoiceRowOfSettings_IsCheckedAwayFromTheWindow_WhenThePageIsOpen() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        var voice = new RecordingVoice();
        var page = new SettingsViewModel(h.Settings, h.Services.GetRequiredService<IAiCapabilities>(), h.Shell, h.Bus, h.Main.Notifications, NullLogger<SettingsViewModel>.Instance, voiceInput: voice);
        page.LoadFromModel(h.Settings.Current);
        Assert.Empty(voice.Threads);

        page.Open();
        await ((AsyncRelayCommand)page.CheckVoiceReadinessCommand).ExecuteAsync(null);

        Assert.NotEmpty(voice.Threads);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, voice.Threads);
        Assert.Equal("Ready. whisper", ((ActionSettingRow)page.FindRow(SettingsCatalog.CheckVoiceReadinessAction)!).StatusText);
    });

    private sealed class RecordingVoice : IVoiceInputService
    {
        public System.Collections.Concurrent.ConcurrentBag<int> Threads { get; } = [];

        public event Action<IVoiceSession>? SessionStarted
        {
            add { }
            remove { }
        }

        public IVoiceSession? ActiveSession => null;

        public VoiceReadiness CheckReadiness()
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            return VoiceReadiness.Ready("whisper");
        }

        public AiResult<IVoiceSession> Start(VoiceSessionOptions options) => AiResult<IVoiceSession>.Fail("test");
    }

    private sealed class SlowReadiness(ManualResetEventSlim release) : IAiFeatureReadinessPort
    {
        public bool AnsweredInTime { get; private set; }

        public event Action? ReadinessChanged
        {
            add { }
            remove { }
        }

        public AiFeatureReadiness Check(AiFeatureId feature)
        {
            AnsweredInTime = release.Wait(GiveUp);
            return new(feature, "Summarize", AiReadinessState.Ready, "ready", "model");
        }

        public IReadOnlyList<AiFeatureReadiness> CheckAll() => [];
    }

    /// <summary>A machine without models that counts how often it is read, and on which threads.</summary>
    public class CountingSetup : DispatchProxy
    {
        public int Readings { get; private set; }

        public HashSet<int> Threads { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IAiModelSetupPort.GetInstalledModels))
            {
                Readings++;
                Threads.Add(Environment.CurrentManagedThreadId);
            }

            return method switch
            {
                { Name: nameof(IAiModelSetupPort.GetMachineProfile) } => new MachineProfileInfo(8, 1L << 34, 1L << 33, "CPU", 4, []),
                _ when method.ReturnType == typeof(string) => "auto",
                _ when method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) =>
                    Array.CreateInstance(method.ReturnType.GetGenericArguments()[0], 0),
                _ => null
            };
        }
    }
}
