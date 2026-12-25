using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.App.Voice;
using Maswadda.Application.Ports;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>What the window shows while something is still being read, and that it answers meanwhile.</summary>
[Trait("Category", "Presentation")]
public sealed class LoadingTests
{
    [Fact]
    public void TheSkeleton_ComesOnlyAfterAShortWait_AndGoesWhenTheWorkEnds() => ElementScreen.OnUi(async () =>
    {
        var quick = new Skeleton { IsLoading = true };
        Assert.Equal(Visibility.Collapsed, quick.Visibility);
        quick.IsLoading = false;

        var slow = new Skeleton { IsLoading = true };
        await Task.Delay(Skeleton.Delay * 3);
        Assert.Equal(Visibility.Collapsed, quick.Visibility);
        Assert.Equal(Visibility.Visible, slow.Visibility);
        Assert.Equal(SystemParameters.ClientAreaAnimation, slow.HasAnimatedProperties);
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(slow);
        Assert.Equal("Loading", peer.GetName());
        Assert.True(peer.IsContentElement());

        slow.IsLoading = false;
        Assert.Equal(Visibility.Collapsed, slow.Visibility);
        Assert.False(slow.HasAnimatedProperties);
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("Dracula")]
    public void TheSkeleton_IsDrawnWithTheThemesBrush(string theme) => ElementScreen.OnUi(async () =>
    {
        var skeleton = new Skeleton { Count = 2, Visibility = Visibility.Visible };
        var host = new Border { Resources = ElementScreen.LoadResources(theme), Child = skeleton, FlowDirection = FlowDirection.RightToLeft };
        await ElementScreen.ShowAsync(host, new Size(300, 200));

        var drawing = Assert.IsType<GeometryDrawing>(VisualTreeHelper.GetDrawing(skeleton).Children[0]);
        Assert.Equal(((SolidColorBrush)host.Resources["BorderStrongBrush"]).Color, ((SolidColorBrush)drawing.Brush).Color);
        Assert.Equal(4, VisualTreeHelper.GetDrawing(skeleton).Children.Count);
    });

    [Fact]
    public void TheModelsPanel_LoadsOnce_ThenKeepsItsLists_AndAFailureReplacesTheSkeleton() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        IAiModelSetupPort setup = DispatchProxy.Create<IAiModelSetupPort, FailingSetup>();
        var machine = (FailingSetup)(object)setup;
        using var vm = new AiModelsSetupViewModel(setup, h.Settings, h.Bus, h.Main.Notifications);
        var loading = new List<bool>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.IsLoading))
            {
                loading.Add(vm.IsLoading);
            }
        };

        machine.Fails = true;
        await vm.RefreshAsync();
        Assert.Equal([true, false], loading);
        Assert.Contains("disk is gone", vm.LoadError, StringComparison.Ordinal);

        machine.Fails = false;
        await vm.RefreshAsync();
        Assert.Null(vm.LoadError);
        Assert.Equal([true, false, true, false], loading);

        await vm.RefreshAsync();
        Assert.Equal(4, loading.Count); // the lists stay on screen while they are read again
    });

    [Fact]
    public void AVoiceAnswer_IsCheckingUntilItIsRead_AwayFromTheWindow() => ElementScreen.OnUi(async () =>
    {
        var port = new RecordingPort();
        var known = new KnownVoiceReadiness(port);
        Assert.False(known.IsKnown);
        Assert.False(known[VoiceStudyCapability.AnswerJudge].CanRun);
        Assert.Empty(port.Threads);

        Assert.True(await known.RefreshAsync());

        Assert.True(known[VoiceStudyCapability.AnswerJudge].CanRun);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, port.Threads);
    });

    [Fact]
    public void ABigPad_DrawsItsFirstCardsAtOnce_AndTheOthersInTurn() => ElementScreen.OnUi(async () =>
    {
        var pad = new StackPanel();
        List<LateCard> cards = [.. Enumerable.Range(0, 30).Select(_ => new LateCard { Child = new Border { Width = 10, Height = 10 } })];
        cards.ForEach(c => pad.Children.Add(c));
        Assert.Equal(LateCard.DrawnAtOnce, cards.Count(c => !c.IsWaiting));
        Assert.All(cards, c => Assert.Equal(c.IsWaiting ? Visibility.Collapsed : Visibility.Visible, c.Child.Visibility));

        using var window = new HwndSource(new HwndSourceParameters("hidden") { WindowStyle = 0, Width = 200, Height = 600 }) { RootVisual = pad };
        for (int i = 0; i < 100 && cards.Any(c => c.IsWaiting); i++)
        {
            await Task.Delay(20);
        }

        Assert.All(cards, c => Assert.False(c.IsWaiting));
        Assert.All(cards, c => Assert.True(c.Child.IsVisible));
        Assert.False(new LateCard().IsWaiting); // a card made later never waits
    });

    private sealed class RecordingPort : IVoiceStudyReadinessPort
    {
        public System.Collections.Concurrent.ConcurrentBag<int> Threads { get; } = [];

        public CapabilityReadiness Check(VoiceStudyCapability capability)
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            return new CapabilityReadiness(capability, true, "voice", "can run");
        }
    }

    /// <summary>A machine without models whose reading can fail.</summary>
    public class FailingSetup : DispatchProxy
    {
        public bool Fails { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method switch
        {
            { Name: nameof(IAiModelSetupPort.GetInstalledModels) } when Fails => throw new IOException("The disk is gone."),
            { Name: nameof(IAiModelSetupPort.GetMachineProfile) } => new MachineProfileInfo(8, 1L << 34, 1L << 33, "CPU", 4, []),
            _ when method!.ReturnType == typeof(string) => "auto",
            _ when method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) =>
                Array.CreateInstance(method.ReturnType.GetGenericArguments()[0], 0),
            _ => null
        };
    }
}
