using System.Windows;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Proposals;

/// <summary>Opens the proposal window and puts the features that use it in the cards' menus and the tasks dashboard.</summary>
public sealed class ProposalHost(MainViewModel main, TaskStepsProposal steps)
{
    public void Attach(Window mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        void Open(ProposalRequest request) => new ProposalWindow(new ProposalViewModel(request)) { Owner = mainWindow }.Show();

        main.Board.ListRowActionProviders.Add(new TaskStepsActions(task => Open(steps.For(task))));
        if (main.Tasks is { } tasks)
        {
            tasks.BreakIntoStepsRequested += (_, task) => Open(steps.For(task));
        }
    }
}
