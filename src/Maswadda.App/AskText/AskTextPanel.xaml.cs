using System.Windows.Controls;
using System.Windows.Threading;

namespace Maswadda.App.AskText;

/// <summary>The question, the answer and its sources (DataContext: <see cref="AskTextViewModel"/>).</summary>
public partial class AskTextPanel : UserControl
{
    public AskTextPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => QuestionBox.Focus());
            }
        };
    }
}
