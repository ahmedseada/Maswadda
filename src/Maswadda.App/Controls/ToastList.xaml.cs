using System.Windows.Controls;

namespace Maswadda.App.Controls;

/// <summary>The short messages of the app, in the corner of a window. Its DataContext is the notification center.</summary>
public partial class ToastList : UserControl
{
    public ToastList() => InitializeComponent();
}
