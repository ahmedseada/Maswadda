using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Draws cards off-screen with the app's own templates and no <c>Application</c> object: other tests count on there being
/// none. Without one, a dictionary loaded by itself cannot find the shared styles, so all of them are read as one document.
/// </summary>
public static partial class ElementScreen
{
    private static readonly string[] AppDictionaries =
        ["Themes/Styles.xaml", "Themes/IconButtons.xaml", "Themes/WindowStyles.xaml", "Settings/SettingRowTemplates.xaml", "Themes/VoiceInput.xaml", ElementChrome.ResourceDictionaryPath];

    /// <summary>The app's resources in one dictionary; <paramref name="theme"/> is Dark, Light or Dracula.</summary>
    public static ResourceDictionary LoadResources(string theme)
    {
        // Registers the pack: scheme that some dictionaries use.
        _ = System.Windows.Application.ResourceAssembly;
        IEnumerable<string> paths = new[] { $"Themes/{theme}Theme.xaml" }
            .Concat(AppDictionaries)
            .Concat(ElementRegistry.Default.All.Select(d => d.ResourceDictionaryPath).OfType<string>().Append(new GenericElementDefinition().ResourceDictionaryPath!))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var document = new StringBuilder("<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><ResourceDictionary.MergedDictionaries>");
        foreach (string path in paths)
        {
            document.Append(Inline(path));
        }

        document.Append("</ResourceDictionary.MergedDictionaries></ResourceDictionary>");
        return (ResourceDictionary)XamlReader.Parse(document.ToString());
    }

    private static string Inline(string path)
    {
        string xaml = File.ReadAllText(RepoPaths.File("src/Maswadda.App/" + path));
        xaml = AppNamespace().Replace(xaml, "clr-namespace:$1;assembly=Maswadda.App\"");
        return MergedDictionary().Replace(xaml, m => Inline(m.Groups[1].Value));
    }

    /// <summary>
    /// A place on the pad for <paramref name="card"/>. It is read from XAML because the templates' paths such as
    /// <c>(elements:ElementChrome.Owner)</c> find their prefix at an ancestor, which is the canvas in the app.
    /// </summary>
    public static Border Host(UIElement card)
    {
        var host = (Border)XamlReader.Parse(
            "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:elements=\"clr-namespace:Maswadda.App.Elements;assembly=Maswadda.App\"/>");
        host.Child = card;
        return host;
    }

    /// <summary>Lays <paramref name="content"/> out as the pad does and waits until its bindings have settled.</summary>
    public static async Task ShowAsync(FrameworkElement content, Size size)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>Runs on its own UI thread; nothing is shown.</summary>
    public static void OnUi(Func<Task> work)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => failure = Pump(work));
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    /// <summary>
    /// The same on a Windows desktop of its own, which nobody sees: windows can be real there and hold the keyboard focus without
    /// taking it from the person at the computer.
    /// </summary>
    public static void OnHiddenDesktop(Func<Task> work)
    {
        nint desktop = CreateDesktop($"MaswaddaTest_{Guid.NewGuid():N}", 0, 0, 0, 0x10000000 /* GENERIC_ALL */, 0);
        Assert.NotEqual(0, desktop);
        ExceptionDispatchInfo? failure = null;

        // A native thread: a managed STA thread has a window of COM from its start, and then cannot change its desktop.
        ThreadStart start = () =>
        {
            try
            {
                Assert.True(SetThreadDesktop(desktop));
                _ = CoInitializeEx(0, 2 /* STA */);
                failure = Pump(work);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        };
        nint thread = CreateThread(0, 0, start, 0, 0, 0);
        _ = WaitForSingleObject(thread, uint.MaxValue);
        CloseHandle(thread);
        CloseDesktop(desktop);
        GC.KeepAlive(start);
        failure?.Throw();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateDesktopW", SetLastError = true)]
    private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint security);

    [DllImport("user32.dll")]
    private static extern bool SetThreadDesktop(nint desktop);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("kernel32.dll")]
    private static extern nint CreateThread(nint security, nint stack, ThreadStart start, nint parameter, uint flags, nint id);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, int apartment);

    /// <summary>Runs <paramref name="work"/> with a dispatcher on this thread until it ends; returns what it threw.</summary>
    private static ExceptionDispatchInfo? Pump(Func<Task> work)
    {
        ExceptionDispatchInfo? failure = null;
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        _ = RunAsync();
        Dispatcher.Run();
        return failure;

        async Task RunAsync()
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        }
    }

    [GeneratedRegex("clr-namespace:(Maswadda\\.App[\\w.]*)\"")]
    private static partial Regex AppNamespace();

    [GeneratedRegex("<ResourceDictionary Source=\"pack://application:,,,/Maswadda\\.App;component/([^\"]+)\"\\s*/>")]
    private static partial Regex MergedDictionary();
}
