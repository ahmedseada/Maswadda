using System.Windows;
using System.Windows.Controls;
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
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true)
        {
            return;
        }

        if (DataContext is AiModelsSetupViewModel existing)
        {
            existing.Refresh();
            return;
        }

        if (App.Services?.GetService(typeof(AiModelsSetupViewModel)) is AiModelsSetupViewModel vm)
        {
            DataContext = vm;
            vm.Refresh();
        }
    }
}
