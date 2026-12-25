using System.Windows.Controls;
using System.Windows.Threading;

namespace Maswadda.App.Launcher.Tools;

public partial class QuestionBar : UserControl
{
    public QuestionBar()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(() => CancelButton.Focus(), DispatcherPriority.Input);
            }
        };
    }
}
