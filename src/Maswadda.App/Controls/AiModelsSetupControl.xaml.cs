using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>
/// The self-contained "AI models" setup panel for Settings → AI & Models: drop it in a page and it brings its own view
/// model (<see cref="AiModelsSetupViewModel"/>) from the app's services unless its DataContext already is one. It reads
/// the models and devices only when it becomes visible, so nothing is scanned at start-up.
/// </summary>
public partial class AiModelsSetupControl : UserControl
{
    public AiModelsSetupControl()
    {
        DataContext = null; // not the page's view model, which has none of what is bound here
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // While the window is being built the page counts as visible until its bindings are read, so look again after that.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (DataContext is not AiModelsSetupViewModel
                && IsVisible
                && App.Services?.GetService(typeof(AiModelsSetupViewModel)) is AiModelsSetupViewModel created)
            {
                DataContext = created;
            }

            if (DataContext is AiModelsSetupViewModel vm)
            {
                vm.IsShown = IsVisible;
            }
        });
    }
}
