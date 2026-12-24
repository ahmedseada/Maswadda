using System.Windows.Controls;

namespace Maswadda.App.Controls;

/// <summary>Shows the AI answers being written (<see cref="ViewModels.AnswerPreviewsViewModel"/>).</summary>
public partial class AnswerPreviewHost : UserControl
{
    public AnswerPreviewHost()
    {
        InitializeComponent();
    }

    // Follow the text as it grows, unless the user scrolled up.
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange > 0 && sender is ScrollViewer viewer
            && e.VerticalOffset >= e.ExtentHeight - e.ExtentHeightChange - e.ViewportHeight - 2)
        {
            viewer.ScrollToEnd();
        }
    }
}
