using System.Windows;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Proposals;

/// <summary>Opens the proposal window and puts the features that use it in the cards' menus and the tasks dashboard.</summary>
public sealed class ProposalHost(MainViewModel main, TaskStepsProposal steps, ActionItemsProposal actionItems, CardSuggestionsProposal suggestions, MeetingPageProposal meeting)
{
    public void Attach(Window mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        void Open(ProposalRequest request) => new ProposalWindow(new ProposalViewModel(request)) { Owner = mainWindow }.Show();

        main.Board.ListRowActionProviders.Add(new TaskStepsActions(task => Open(steps.For(task))));
        main.Board.CardActionProviders.Add(new ActionItemsActions(card => Open(actionItems.For(card))));
        main.Board.CardActionProviders.Add(new CardSuggestionsActions(card => Open(suggestions.For(card))));
        var meetings = new MeetingPageActions(card => Open(meeting.For(card)), (audio, at) => main.Preview.PlayFrom(audio, at.TotalSeconds));
        main.Board.CardActionProviders.Add(meetings);
        main.Board.ListRowActionProviders.Insert(0, meetings); // a row shows the icon of its first action
        if (main.Tasks is { } tasks)
        {
            tasks.BreakIntoStepsRequested += (_, task) => Open(steps.For(task));
        }
    }
}
