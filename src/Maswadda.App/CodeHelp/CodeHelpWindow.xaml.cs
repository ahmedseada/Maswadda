using System.Windows;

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
    }
}
