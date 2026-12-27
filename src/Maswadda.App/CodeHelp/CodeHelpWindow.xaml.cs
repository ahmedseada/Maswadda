using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Maswadda.App.CodeHelp;

/// <summary>Shows what the model writes about a card's code. Closing it stops the model and changes nothing.</summary>
public partial class CodeHelpWindow : Window
{
    public CodeHelpWindow(CodeHelpViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        Closed += (_, _) => viewModel.Close();
        if (viewModel.StartsAtOnce)
        {
            Loaded += (_, _) => viewModel.StartCommand.Execute(null);
        }

        if (viewModel.Prompt is not null)
        {
            (Width, Height, MinHeight) = (600, 440, 260);
            Loaded += (_, _) => Dispatcher.BeginInvoke(() => PromptBox.Focus(), DispatcherPriority.Background); // drawn first, so the window answers sooner
        }
    }

    private void OnPromptKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && DataContext is CodeHelpViewModel window)
        {
            e.Handled = true;
            if (window.StartCommand.CanExecute(null))
            {
                window.StartCommand.Execute(null);
            }
        }
    }
}
