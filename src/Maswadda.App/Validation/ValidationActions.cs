using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Validation;

namespace Maswadda.App.Validation;

/// <summary>
/// The card actions of the Validation feature, shared by every element that can be validated (Code and FolderShortcut
/// call <see cref="Contribute"/> from their <c>ContributeActions</c>). The commands route to the main window, where
/// <see cref="ValidationPanelHost"/> handles them; the run is user-started, visible in the Validation panel and
/// cancellable there.
/// </summary>
public static class ValidationActions
{
    public const string RunTestsId = "validation.runTests";
    public const string ShowResultsId = "validation.showResults";

    /// <summary>Adds "Run Tests in Sandbox" (and "Show Test Results" once the card has a result) for <paramref name="card"/>.</summary>
    public static void Contribute(ActionList actions, CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(card);
        if (!ValidationTargetResolver.CanValidate(card.ItemType))
        {
            return;
        }

        bool running = ValidationBadgeStore.Current?.IsRunning(card.Id) == true;
        actions.Add(new ActionDescriptor(RunTestsId, "Run Tests in Sandbox", Route(ValidationCommands.RunTests, card))
        {
            Group = ActionGroups.Element,
            Order = 50,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IsEnabled = !running,
            ToolTip = running
                ? "A test run for this card is in progress (see the Validation panel to cancel it)"
                : "Build and test this card's project (or snippet) in an isolated copy, then show a pass/fail badge on the card"
        });

        if (ValidationBadgeStore.Current?.Get(card.Id) is not null)
        {
            actions.Add(new ActionDescriptor(ShowResultsId, "Show Test Results", Route(ValidationCommands.ShowResult, card.Id))
            {
                Group = ActionGroups.Element,
                Order = 51,
                Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
                ToolTip = "Open the Validation panel on this card's last run (output, failures, re-run)"
            });
        }
    }

    /// <summary>A command that raises <paramref name="routed"/> on the main window with <paramref name="parameter"/>.</summary>
    private static ICommand Route(RoutedCommand routed, object parameter) =>
        new RelayCommand(() =>
        {
            if (System.Windows.Application.Current?.MainWindow is IInputElement window)
            {
                routed.Execute(parameter, window);
            }
        });
}
