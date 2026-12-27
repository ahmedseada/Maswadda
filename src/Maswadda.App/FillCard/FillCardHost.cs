using System.Windows;
using Maswadda.App.CodeHelp;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Databases;
using Maswadda.Application.Elements;
using Maswadda.Application.FillCard;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.FillCard;

/// <summary>
/// ✦ on a card (W18): the box with the user's words, the answer against what is there, and one undo step for an accepted one.
/// It only writes the card. Nothing is run, switched on or sent, and what runs the card sees a change that the user did not type.
/// </summary>
public sealed class FillCardHost(
    IFillCardPort port, ICanvasItemRepository cards, IUiDeliveryBus bus, IDateTimeProvider clock, MermaidRenderService mermaid, ChatModelListing models,
    INotificationCenter notifications, IModelLeaseManagerPort? leases = null)
{
    public void Attach(Window window, BoardViewModel board)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(board);
        board.FillCard = async card =>
        {
            await card.CommitTypedAsync(); // what is being typed is part of the card
            if (Of(card) is { } request)
            {
                new CodeHelpWindow(new CodeHelpViewModel(request, bus)) { Owner = window }.Show();
            }
        };
    }

    /// <summary>The box for a card as it is now; null for one without ✦.</summary>
    public CodeHelpRequest? Of(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Host is not BoardViewModel board || CardFills.Of(card.ItemType, card.Model.CodeLanguage) is not { } fill)
        {
            return null;
        }

        string title = card.Title;
        string? before = card.Model.TextContent;
        bool isNew = card.IsAsNew;
        string shown = isNew ? string.Empty : fill.Show(before);
        var prompt = new CodeHelpPrompt(HintOf(fill, isNew), NoteOf(fill, isNew));
        var choice = new ChatModelChoiceViewModel(models, feature: fill.Type == CanvasItemType.Database ? AiFeatureId.AskDatabase : AiFeatureId.FillCard);
        choice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatModelChoiceViewModel.SelectedPath))
            {
                _ = choice.UnloadOthersAsync(leases, OnError);
            }
        };
        _ = ListAsync(choice);
        (string Text, FillResult Taken)? read = null; // fields are shown as lines, so their answer is kept here
        return new CodeHelpRequest
        {
            Title = "Fill with Idrak",
            About = title,
            Prompt = prompt,
            Models = choice,
            Warning = fill.Type switch
            {
                CanvasItemType.Command or CanvasItemType.Database or CanvasItemType.ApiRequest or CanvasItemType.RequestChain or CanvasItemType.Ssh or CanvasItemType.Terminal
                    or CanvasItemType.LoadTest or CanvasItemType.TestServer or CanvasItemType.AgenticCode or CanvasItemType.McpTool => "Read it well: it can be wrong. Accepting fills the card and runs nothing.",
                CanvasItemType.Hook or CanvasItemType.Event => "It can be wrong. Accepting fills the card and leaves its switch off.",
                _ => "It can be wrong, so read it first."
            },
            AcceptLabel = "Accept",
            Original = shown.Length == 0 ? null : shown,
            IsReadOnly = !fill.IsText,
            IsPage = fill.Form == FillForm.Text || !fill.IsText,
            DrawAsync = fill.Type == CanvasItemType.Mermaid ? (text, ct) => mermaid.RenderAsync(text, DiagramFromCode.IsDarkTheme(), ct: ct) : null,
            MustDraw = fill.Type == CanvasItemType.Mermaid,
            AskAsync = async (preview, ct) =>
            {
                if (fill.WhyNotYet(before) is { } notYet)
                {
                    return AiResult<CodeHelpAnswer>.Fail(notYet);
                }

                AiResult<FillCardReply> asked = card is DatabaseElementViewModel database
                    ? await AskDatabaseAsync(database, prompt.Text, choice.SelectedPath, preview, ct).ConfigureAwait(false)
                    : await port.WriteAsync(fill.Ask(prompt.Text, title, before, isNew, choice.SelectedPath), preview, ct).ConfigureAwait(false);
                if (asked.Value is not { } reply)
                {
                    return new AiResult<CodeHelpAnswer>(asked.Status, null, asked.Message);
                }

                FillResult result = reply.Problem is { } problem ? FillResult.DoesNotFit(problem) : Take(fill, before, reply.Text);
                string answer = result.Stored is { } stored && !fill.IsText ? fill.Show(stored) : reply.Text;
                if (!ct.IsCancellationRequested)
                {
                    read = (answer, result);
                }

                string? notice = string.Join(' ', new[] { reply.Notice, result.Note }.OfType<string>());
                return AiResult<CodeHelpAnswer>.Ok(new CodeHelpAnswer(answer, reply.Model, notice.Length == 0 ? null : notice, result.Problem));
            },
            AcceptAsync = async text =>
            {
                FillResult result = read is { } kept && kept.Text == text ? kept.Taken : Take(fill, before, text);
                return result.Stored is { } stored ? await AcceptAsync(board, card, before, stored) : $"This does not fit the card. {result.Problem}";
            }
        };
    }

    private FillResult Take(CardFill fill, string? before, string answer)
    {
        FillResult result = fill.Take(before, answer, clock);
        return result.Stored is { } stored && fill.Type == CanvasItemType.Latex
            && LatexElementViewModel.ValidateFormula(LatexElementCore.Load(stored).Source).FirstOrDefault(d => d.IsError) is { } wrong
            ? FillResult.DoesNotFit(wrong.ToString()) : result;
    }

    /// <summary>The card's own Ask (C20), which knows the names of the tables.</summary>
    private async Task<AiResult<FillCardReply>> AskDatabaseAsync(DatabaseElementViewModel card, string question, string? modelPath, IProgress<string> preview, CancellationToken ct)
    {
        Task<AiResult<AskDatabaseReply>>? asking = null;
        await bus.RunOnUiAsync(() => { asking = card.WriteQueryForAsync(question, modelPath, preview, ct); }, CancellationToken.None).ConfigureAwait(false);
        AiResult<AskDatabaseReply> asked = await asking!.ConfigureAwait(false);
        return asked is { Value: { } query }
            ? AiResult<FillCardReply>.Ok(new FillCardReply(query.Sql, query.ModelName))
            : new AiResult<FillCardReply>(asked.Status, null, asked.Message);
    }

    /// <summary>Writes the card as one undo step, unless it is gone or was changed since the box was opened. Null when it is done.</summary>
    private async Task<string?> AcceptAsync(BoardViewModel board, CanvasItemViewModel card, string? before, string after)
    {
        await card.CommitTypedAsync();
        return await CardWrites.OneByOneAsync(cards, async () =>
        {
            CanvasItem? stored = await cards.GetByIdAsync(card.Id);
            if (stored is null || !board.Items.Contains(card))
            {
                return "The card is not on the open pad any more. Nothing was changed.";
            }

            if (card.IsHeld)
            {
                return "The card cannot be changed now. Nothing was changed.";
            }

            if ((card.Model.TextContent ?? string.Empty) != (before ?? string.Empty) || (stored.TextContent ?? string.Empty) != (before ?? string.Empty))
            {
                return "The card was changed meanwhile, so nothing was written over it. Close this box and open ✦ again.";
            }

            card.ApplyFill(after, clock.UtcNow);
            await board.SaveCardsAsync($"Fill “{card.Title}”", [card.Model]);
            return null;
        });
    }

    private async Task ListAsync(ChatModelChoiceViewModel choice)
    {
        try
        {
            await choice.ListAsync(withFits: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }

    private void OnError(Exception ex) => notifications.ReportCrash("Fill Card", ex);

    private static string HintOf(CardFill fill, bool isNew) => isNew || fill.IsPrivate || fill.OnlyAdds
        ? $"What should this card hold? For example: {ExampleOf(fill.Type)}"
        : "What should change? For example: make it shorter";

    private static string ExampleOf(CanvasItemType type) => type switch
    {
        CanvasItemType.Mermaid => "how an order is paid and shipped",
        CanvasItemType.TaskList => "what to pack for three days in Alexandria",
        CanvasItemType.Table => "three phones with price and weight",
        CanvasItemType.Code => "a Python function that reads a CSV file",
        CanvasItemType.Calc => "rent 9000, food 4000, and what is left of 20000",
        CanvasItemType.Command => "the ten largest files in this folder",
        CanvasItemType.ApiRequest or CanvasItemType.RequestChain => "get the first page of users from https://api.example.com",
        CanvasItemType.Database => "orders of the last seven days",
        CanvasItemType.Latex => "the solution of a quadratic equation",
        CanvasItemType.Calendar or CanvasItemType.Agenda => "dentist on Sunday at 14:00 for half an hour",
        CanvasItemType.Reminder => "call Mona tomorrow at 9",
        CanvasItemType.Timer => "25 minutes",
        CanvasItemType.Contact => "Mona Ali, designer at Nile, mona@nile.example",
        CanvasItemType.Hook => "add a card when the text says error",
        CanvasItemType.Event => "every day at 9",
        CanvasItemType.Ssh => "user deploy on web1.example.com, port 2222",
        _ => "the steps to publish a new version"
    };

    private static string? NoteOf(CardFill fill, bool isNew) =>
        fill.OnlyAdds && !isNew ? "What is there stays; the new entries are added. The model does not see what is there."
        : fill.IsPrivate && !isNew ? "This card is private: the model gets only your words and not what is in the card." : null;
}
