using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Controls;

namespace Maswadda.App.AppWindows.Export;

/// <summary>The dialog of "Export as App…". Closing it stops an export that runs.</summary>
public partial class ExportAsAppWindow : Window
{
    private readonly ExportAsAppViewModel _viewModel;
    private bool _isClosed;

    public ExportAsAppWindow(ExportAsAppViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        viewModel.CloseRequested += (_, _) => Close();
        Closed += (_, _) =>
        {
            _isClosed = true;
            viewModel.Close();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                viewModel.CancelCommand.Execute(null);
            }
        };
    }

    /// <summary>
    /// Shows it in steps, so that the other windows go on in between. A visible window that changes its size waits each time for
    /// the drawing of the whole app, so it gets its size before it is shown: filled when the reading is quick, and with the
    /// skeleton when it is not.
    /// </summary>
    public async Task OpenAsync()
    {
        if (!await IsStillOpenAsync())
        {
            return;
        }

        DataContext = _viewModel;
        Task loading = _viewModel.LoadAsync(); // says itself what went wrong
        if (!await IsStillOpenAsync())
        {
            return;
        }

        new WindowInteropHelper(this).EnsureHandle();
        await Task.WhenAny(loading, Task.Delay(Skeleton.Delay));
        if (!await IsStillOpenAsync())
        {
            return;
        }

        // Until it is shown the window itself measures as nothing, so what is in it is asked.
        ApplyTemplate();
        var all = (UIElement)VisualTreeHelper.GetChild(this, 0);
        all.Measure(new Size(Width, MaxHeight));
        (SizeToContent, Height) = (SizeToContent.Manual, all.DesiredSize.Height);
        if (!await IsStillOpenAsync())
        {
            return;
        }

        all.Arrange(new Rect(0, 0, Width, Height));
        if (!await IsStillOpenAsync())
        {
            return;
        }

        Show();
        SizeToContent = SizeToContent.Height; // a problem, a progress bar and slow reading still change it
        _ = FocusNameAsync(loading);
    }

    private async Task FocusNameAsync(Task loading)
    {
        await loading;
        NameBox.Focus();
        NameBox.SelectAll();
    }

    /// <summary>Lets the other windows go on, and then says whether nobody closed this one.</summary>
    private async Task<bool> IsStillOpenAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        return !_isClosed;
    }
}
