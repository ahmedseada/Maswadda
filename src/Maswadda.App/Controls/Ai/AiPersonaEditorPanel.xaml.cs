using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels.Ai;

namespace Maswadda.App.Controls.Ai;

/// <summary>Self-contained per-pad AI persona editor overlay (L3.26); bind its DataContext to an AiPersonaViewModel.</summary>
public partial class AiPersonaEditorPanel : UserControl
{
    public AiPersonaEditorPanel()
    {
        InitializeComponent();
    }

    private void OnScrimMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender) && DataContext is AiPersonaViewModel vm)
        {
            vm.CloseEditorCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnCardKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is AiPersonaViewModel vm)
        {
            vm.CloseEditorCommand.Execute(null);
            e.Handled = true;
        }
    }
}
