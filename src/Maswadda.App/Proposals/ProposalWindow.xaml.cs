using System.Windows;

namespace Maswadda.App.Proposals;

/// <summary>Shows a list that the model proposed, to tick and edit. Closing it stops the model and changes nothing.</summary>
public partial class ProposalWindow : Window
{
    public ProposalWindow(ProposalViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        Loaded += (_, _) => viewModel.AgainCommand.Execute(null);
        Closed += (_, _) => viewModel.Stop();
    }
}
