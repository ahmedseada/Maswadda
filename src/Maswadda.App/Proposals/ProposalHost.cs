using System.Windows;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Proposals;

/// <summary>Opens the proposal window and puts the features that use it in the cards' menus and the tasks dashboard.</summary>
public sealed class ProposalHost(MainViewModel main, TaskStepsProposal steps, ActionItemsProposal actionItems, CardSuggestionsProposal suggestions)
{
    public void Attach(Window mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        void Open(ProposalRequest request) => new ProposalWindow(new ProposalViewModel(request)) { Owner = mainWindow }.Show();

        main.Board.ListRowActionProviders.Add(new TaskStepsActions(task => Open(steps.For(task))));
        main.Board.CardActionProviders.Add(new ActionItemsActions(card => Open(actionItems.For(card))));
        main.Board.CardActionProviders.Add(new CardSuggestionsActions(card => Open(suggestions.For(card))));
        if (main.Tasks is { } tasks)
        {
            tasks.BreakIntoStepsRequested += (_, task) => Open(steps.For(task));
        }
    }
}
