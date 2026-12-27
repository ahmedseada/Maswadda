using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;
using Maswadda.Application.FillCard;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>✦ in every card's header (W18): the user says what the card should hold and the model writes it.</summary>
public abstract partial class CanvasItemViewModel
{
    public const string FillActionId = "card.fill";

    private ICommand? _fillCommand;

    /// <summary>Opens the box for this card only, also when others are selected too.</summary>
    public ICommand FillCommand => _fillCommand ??= new AsyncRelayCommand(
        () => CanFill && Host is BoardViewModel { FillCard: { } fill } ? fill(this) : Task.CompletedTask,
        onError: ex => Notifications.ReportCrash($"Fill {Definition.DisplayName}", ex));

    /// <summary>
    /// Which cards have ✦ is said in <see cref="CardFills"/>. It is off without AI, for guests of a shared pad, and in windows that do
    /// not offer it, such as an exported app.
    /// </summary>
    public bool CanFill => CardFills.Has(ItemType) && !IsHeld && Host is BoardViewModel { FillCard: not null } board && board.CreateActionContext().IsAiEnabled;

    /// <summary>The card holds only what a new one has.</summary>
    internal bool IsAsNew => !HasOwnContent;

    /// <summary>Puts an accepted answer in the card, as a change that nobody typed: what runs the card asks again. The host saves the model.</summary>
    internal void ApplyFill(string text, DateTimeOffset now)
    {
        bool wasNew = IsAsNew;
        IsEditing = false;
        Model.UpdateText(text, now);
        if (ItemType == CanvasItemType.Code)
        {
            if (wasNew && !AutoCodeLanguage.IsOn(Model))
            {
                Model.SetCodeLanguage(AutoCodeLanguage.Find(text, Model.CodeLanguage), now);
            }

            AutoCodeLanguage.Follow(Model, now);
        }

        RefreshFromModel();
        NotifyContentState();
    }
}
