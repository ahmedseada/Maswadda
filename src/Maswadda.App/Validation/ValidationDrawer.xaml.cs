using System.Windows.Controls;

namespace Maswadda.App.Validation;

/// <summary>Slide-over panel for sandboxed build/test runs (DataContext: <see cref="ValidationPanelViewModel"/>).</summary>
public partial class ValidationDrawer : UserControl
{
    public ValidationDrawer()
    {
        InitializeComponent();
    }

    private void OnOutputTextChanged(object sender, TextChangedEventArgs e) => (sender as TextBox)?.ScrollToEnd();
}
