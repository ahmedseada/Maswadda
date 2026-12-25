using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>The AI settings page: closed lists show the item's name, and the machine line names every GPU.</summary>
[Trait("Category", "Presentation")]
public sealed class AiSettingsScreenTests
{
    [Fact]
    public void AClosedList_ShowsTheItemsLabel_NotItsCodeText()
    {
        string? shown = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var styles = (ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Maswadda.App;component/Themes/Styles.xaml", UriKind.Relative));
                var list = new ComboBox
                {
                    Style = (Style)styles[typeof(ComboBox)],
                    ItemsSource = new[] { new DeviceOptionRow("global", "Use the global choice") },
                    DisplayMemberPath = nameof(DeviceOptionRow.Label),
                    SelectedIndex = 0
                };
                list.Measure(new Size(300, 40));
                list.Arrange(new Rect(0, 0, 300, 40));
                list.UpdateLayout();
                shown = Texts(list).SingleOrDefault(t => t.Length > 0);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal("Use the global choice", shown);
    }

    [Fact]
    public void AListYouCanTypeIn_ShowsItsText_AndTakesWhatIsTyped()
    {
        string? shown = null, typed = null, picked = null;
        double height = 0;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var styles = (ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Maswadda.App;component/Themes/Styles.xaml", UriKind.Relative));
                var list = new ComboBox { Style = (Style)styles[typeof(ComboBox)], ItemsSource = new[] { "claude", "agy" }, IsEditable = true, IsTextSearchEnabled = false, Text = "claude" };
                list.Measure(new Size(240, 40));
                list.Arrange(new Rect(0, 0, 240, 30));
                list.UpdateLayout();
                var box = (TextBox)list.Template.FindName("PART_EditableTextBox", list);
                shown = box.IsVisible || box.Visibility == Visibility.Visible ? box.Text : null;
                height = box.ActualHeight;
                box.Text = "codex";
                typed = list.Text;
                list.SelectedItem = "agy";
                picked = box.Text;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(("claude", "codex", "agy"), (shown, typed, picked));
        Assert.InRange(height, 14, 30);
    }

    [Fact]
    public async Task ThisMachine_NamesEveryGpuOnce()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        const long Gb = 1L << 30;
        IAiModelSetupPort setup = DispatchProxy.Create<IAiModelSetupPort, SetupProxy>();
        ((SetupProxy)(object)setup).Machine = new MachineProfileInfo(8, 32 * Gb, 16 * Gb, "CPU", 4,
        [
            new DetectedComputeDevice("cpu", "cpu", "CPU", "CPU", 32 * Gb, true),
            new DetectedComputeDevice("cuda:0", "cuda", "CUDA", "Card A", 8 * Gb, true),
            new DetectedComputeDevice("vulkan:0", "vulkan", "Vulkan", "Card B", 16 * Gb, true),
            new DetectedComputeDevice("vulkan:1", "vulkan", "Vulkan", "Card A", 8 * Gb, true),
            new DetectedComputeDevice("hip", "hip", "HIP", "HIP", null, false, "no driver")
        ]);
        using var vm = new AiModelsSetupViewModel(setup, h.Settings, h.Bus, h.Main.Notifications);

        await vm.RefreshAsync();

        Assert.EndsWith("GPU: Card A (8 GB); Card B (16 GB).", vm.MachineSummary, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock text)
            {
                yield return text.Text;
            }

            foreach (string inner in Texts(child))
            {
                yield return inner;
            }
        }
    }

    /// <summary>Answers the machine and devices; every list is empty.</summary>
    public class SetupProxy : DispatchProxy
    {
        public MachineProfileInfo Machine { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IAiModelSetupPort.GetMachineProfile) => Machine,
            nameof(IAiModelSetupPort.GetDevices) => Machine.Devices,
            _ when method.ReturnType == typeof(string) => "auto",
            _ when method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) =>
                Array.CreateInstance(method.ReturnType.GetGenericArguments()[0], 0),
            _ => null
        };
    }
}
