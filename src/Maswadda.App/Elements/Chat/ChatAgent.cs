using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.IO;
using System.Runtime.InteropServices;
using Maswadda.App.Proposals;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Documents;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>The numbers the agent knows the cards of a pad by. A card keeps its number while its Chat card is open.</summary>
public sealed class AgentNumbers
{
    private readonly Dictionary<Guid, int> _numbers = [];

    public int Next => _numbers.Count + 1;

    public int Of(Guid card)
    {
        if (!_numbers.TryGetValue(card, out int number))
        {
            _numbers[card] = number = Next;
        }

        return number;
    }
}

/// <summary>What the agent may do in the app beyond its pad. The main window has it; an app window and a guest do not.</summary>
public interface IAgentShell
{
    IReadOnlyList<AgentPadName> Pads { get; }

    AppTheme SelectedTheme { get; set; }

    /// <summary>Makes a pad without opening it.</summary>
    Task<Guid> CreatePadAsync(string name);

    Task RenamePadAsync(Guid pad, string name);

    /// <summary>Opens a pad in its own tab, and goes to <paramref name="card"/> when it is given.</summary>
    Task ShowAsync(Guid pad, Guid? card = null);

    /// <summary>Asks where, and saves a picture of the open pad there. Returns the file's name, or null when the user did not want it.</summary>
    Task<string?> SavePictureAsync();
}

/// <summary>
/// One request to the agent of a Chat card (R5): it reads the open pad, asks the user before every change, and makes only
/// the changes the user accepted, through the pad's own history. Its state is for the UI thread.
/// </summary>
public sealed class ChatAgentRun(BoardViewModel board, Guid chat, AgentNumbers numbers, IUiDeliveryBus bus, IDateTimeProvider clock) : ObservableObject, IPadAgentDesk
{
    private readonly Guid _pad = board.ActiveBoard!.Id;
    private readonly HashSet<Guid> _changed = [];
    private TaskCompletionSource<bool>? _answer;
    private AgentQuestion? _question;
    private CanvasChangeSet? _step;
    private string? _stage;
    private bool _acceptsAll;
    private int _inStep;
    private Guid? _leaveTo;

    private IAgentShell? Shell => board.CreationServices as IAgentShell;

    /// <summary>The pad to open when the answer is there: opening it at once would close this card and end the request.</summary>
    internal Guid? LeaveTo => _leaveTo;

    /// <summary>What the searches found on other pads.</summary>
    internal IReadOnlyList<AgentFound> Elsewhere { get; set; } = [];

    /// <summary>It changes the pad through this window's view of it.</summary>
    internal bool WorksOn(object? host) => ReferenceEquals(host, board);

    /// <summary>The change the user is asked about now; null while nothing is asked.</summary>
    public AgentQuestion? Question
    {
        get => _question;
        private set => SetProperty(ref _question, value);
    }

    /// <summary>What takes time now, or null.</summary>
    public string? Stage
    {
        get => _stage;
        private set => SetProperty(ref _stage, value);
    }

    /// <summary>What was changed and what was not, in order.</summary>
    public ObservableCollection<ChatStepData> Steps { get; } = [];

    /// <summary>Why the request was ended from outside, when the user did not press Stop.</summary>
    public string? EndedBecause { get; private set; }

    /// <summary>The cards of the pad that were changed.</summary>
    public IReadOnlyCollection<Guid> Changed => _changed;

    /// <summary>The user's answer to <see cref="Question"/>.</summary>
    /// <param name="all">Also accepts the next changes of this request, but never one that is always asked (<see cref="AgentChange.AlwaysAsk"/>).</param>
    public void Answer(bool accept, bool all = false)
    {
        if (_answer is { } waiting && !(all && Question is { AlwaysAsk: true }))
        {
            _acceptsAll |= accept && all;
            _answer = null;
            Question = null;
            waiting.TrySetResult(accept);
        }
    }

    /// <summary>"yes" and "no" typed in the message box, in English or Arabic; null for anything else.</summary>
    public static bool? Typed(string text) => text.Trim().TrimEnd('.', '!', '،').ToLowerInvariant() switch
    {
        "yes" or "y" or "نعم" => true,
        "no" or "n" or "لا" => false,
        _ => null
    };

    internal void EndBecause(string reason) => EndedBecause ??= reason;

    /// <inheritdoc />
    public async Task<AgentPad> ReadAsync(CancellationToken ct)
    {
        AgentPad? pad = null;
        await bus.RunOnUiAsync(() => { pad = Read(); }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return pad ?? throw new InvalidOperationException("The pad is not open.");
    }

    /// <inheritdoc />
    public async Task<bool> AskAsync(AgentChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await bus.RunOnUiAsync(() =>
        {
            // A change that cannot be made is not asked about: ApplyAsync says why.
            if (WhyNot(change) is not null || (_acceptsAll && !change.AlwaysAsk))
            {
                answer.TrySetResult(true);
                return;
            }

            _answer = answer;
            Question = AgentQuestion.For(change, id => Card(id)?.Model.TextContent);
        }, ct).ConfigureAwait(false);

        bool accepted;
        await using (ct.Register(() => answer.TrySetCanceled(ct)))
        {
            try
            {
                accepted = await answer.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await bus.RunOnUiAsync(() =>
                {
                    _answer = null;
                    Question = null;
                }, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        if (!accepted)
        {
            await bus.RunOnUiAsync(() => Steps.Add(new ChatStepData(change.Summary, "skipped")), CancellationToken.None).ConfigureAwait(false);
        }

        return accepted;
    }

    /// <inheritdoc />
    public async Task<string?> ApplyAsync(AgentChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        string? why = null;
        await bus.RunOnUiAsync(async () =>
        {
            // Stop can come after the yes. What was started below is finished: a change is never half made.
            ct.ThrowIfCancellationRequested();
            if (board.ActiveBoard?.Id == _pad)
            {
                await board.CommitAllEditsAsync();
            }

            why = WhyNot(change);
            if (why is not null)
            {
                Steps.Add(new ChatStepData(change.Summary, why));
                return;
            }

            if (!change.IsOnPad)
            {
                (why, string? back) = await ApplyToAppAsync(change);
                Steps.Add(new ChatStepData(change.Summary, why, why is null ? back : null));
                return;
            }

            string together = $"Agent: {_inStep + 1} changes";
            CardGraphEdit? edit = EditOf(change);
            if (edit is null || await board.CommitAgentEditAsync(edit, _step, together) is not { } step)
            {
                why = edit is null ? "the calendar is full" : "it could not be saved";
                Steps.Add(new ChatStepData(change.Summary, why));
                return;
            }

            _step = step;
            _inStep = step.Description == together ? _inStep + 1 : 1;
            _changed.UnionWith(change.Changed.Select(c => c.After.Id).Concat(change.Added.Select(c => c.Id)).Concat(change.Linked.SelectMany(l => new[] { l.From.Id, l.To.Id })));
            _changed.ExceptWith(change.Removed.Select(c => c.Id));
            if (change is { Action: AgentAction.Event, Source: { } calendar })
            {
                _changed.Add(calendar.Id);
            }

            if (change.Action is AgentAction.Timer or AgentAction.Reminder or AgentAction.Event)
            {
                (board.AppServices?.GetService(typeof(ScheduledAlertService)) as ScheduledAlertService)?.RequestCheck();
            }

            Steps.Add(new ChatStepData(change.Summary));
        }, CancellationToken.None).ConfigureAwait(false);
        return why is null ? null : $"Nothing was changed: {why}." + (change.Touched.Count > 0 && _leaveTo is null ? " Look at the card again with find_cards." : string.Empty);
    }

    // Why it was not done, and how the user puts it back.
    private async Task<(string? Why, string? Back)> ApplyToAppAsync(AgentChange change)
    {
        if (Shell is not { } shell)
        {
            return ("this window cannot do it", null);
        }

        switch (change.Action)
        {
            case AgentAction.CreatePad:
                _leaveTo = await shell.CreatePadAsync(change.Name);
                return (null, "It can be deleted in the sidebar.");
            case AgentAction.OpenPad when shell.Pads.All(p => p.Id != change.Pad!.Id):
                return ("the pad was deleted meanwhile", null);
            case AgentAction.OpenPad:
                _leaveTo = change.Pad!.Id;
                return (null, "This pad stays open in its tab.");
            case AgentAction.RenamePad:
                await shell.RenamePadAsync(_pad, change.Name);
                return (null, $"It was “{change.Before.Title}”; the sidebar can rename it back.");
            case AgentAction.Theme:
                shell.SelectedTheme = Enum.Parse<AppTheme>(change.Name, ignoreCase: true);
                return (null, $"It was {AgentTimes.LookOf(change.Before.Theme)}; Alt+T changes it.");
            default:
                try
                {
                    return await shell.SavePictureAsync() is { } file ? (null, $"The file is “{file}”.") : ("you chose no place", null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
                {
                    return ($"the picture could not be saved: {ex.Message}", null);
                }
        }
    }

    /// <inheritdoc />
    public void Report(string? stage) => _ = bus.RunOnUiAsync(() => { Stage = stage; });

    private CanvasItemViewModel? Card(Guid id) => board.Items.FirstOrDefault(i => i.Id == id);

    // Null when the pad is not open.
    private AgentPad? Read()
    {
        if (board.ActiveBoard?.Id != _pad)
        {
            return null;
        }

        // Every card gets its number, also those the agent does not see, so the numbers do not tell how many those are.
        var cards = board.Items.Select(i => (Item: i, Number: numbers.Of(i.Id))).ToList();
        AgentCard[] seen = [.. cards.Where(c => IsKnown(c.Item)).Select(c => ToCard(c.Item, c.Number))];
        HashSet<Guid> ids = [.. seen.Select(c => c.Id)];
        return new AgentPad(
            [.. seen],
            [.. board.Connections.Where(l => ids.Contains(l.Source.Id) && ids.Contains(l.Target.Id)).Select(l => (l.Source.Id, l.Target.Id))],
            numbers.Next)
        {
            Id = _pad,
            Pads = Shell?.Pads ?? [],
            Theme = Shell?.SelectedTheme.ToString().ToLowerInvariant() ?? string.Empty,
            Now = TimeZoneInfo.ConvertTime(clock.UtcNow, TimeZoneInfo.Local).DateTime
        };
    }

    // Secrets and chats, and every other card that gives AI features nothing, do not exist for the agent.
    internal static bool IsKnown(CanvasItemViewModel card) =>
        !PrivateCards.Has(card.ItemType) && card.AiContextText is not null;

    private static AgentCard ToCard(CanvasItemViewModel card, int number)
    {
        string type = AgentText.TypeOf(card.ItemType);
        string text = AgentText.Editable.Contains(type) ? AgentText.ToModel(type, card.TextContent) : ReadableText(card);
        return new AgentCard(
            card.Id, number, type, card.Title, text, card.Model.Bounds.X, card.Model.Bounds.Y, card.Model.Bounds.Width, card.EffectiveHeight,
            BoardCommandColors.NameOfBackground(card.Model.BackgroundColor), ChatElementViewModel.GivesAllToAi(card))
        {
            Folded = card.Model.IsCollapsed
        };
    }

    private static string ReadableText(CanvasItemViewModel card)
    {
        string text = card.AiContextText ?? string.Empty;
        string body = text.StartsWith(card.Title, StringComparison.Ordinal) ? text[card.Title.Length..].TrimStart('\r', '\n') : text;
        return $"{body}\n{PdfCardText.SearchText(card.Model)}".Trim().ReplaceLineEndings("\n");
    }

    /// <summary>Why the change cannot be made as it was shown, or null.</summary>
    private string? WhyNot(AgentChange change)
    {
        if (Read() is not { } now)
        {
            return "the pad is not open any more";
        }

        if (_leaveTo is not null && change.Action != AgentAction.Theme)
        {
            return "you go to another pad, and what follows was meant for that one. Ask again there";
        }

        foreach (AgentCard shown in change.Touched)
        {
            if (now.Find(shown.Id) is not { } card)
            {
                return $"“{shown.Title}” is not on the pad any more";
            }

            if (Card(shown.Id) is { IsHeld: true } held)
            {
                return held.HeldBy is { } name ? $"{name} is typing in “{shown.Title}”" : $"“{shown.Title}” cannot be changed";
            }

            bool same = change.Action switch
            {
                AgentAction.Edit or AgentAction.SetTask or AgentAction.Delete or AgentAction.Translate or AgentAction.Summarize or AgentAction.Explain => card.Title == shown.Title && card.Text == shown.Text,
                AgentAction.Move or AgentAction.Arrange => (card.X, card.Y) == (shown.X, shown.Y),
                AgentAction.Color => card.Color == shown.Color,
                AgentAction.Fold => card.Folded == shown.Folded,
                _ => true
            };
            if (!same)
            {
                return $"“{shown.Title}” was changed meanwhile";
            }
        }

        return null;
    }

    // Null when the calendar has no room for one more event.
    private CardGraphEdit? EditOf(AgentChange change)
    {
        DateTimeOffset now = clock.UtcNow;
        List<CanvasItem> cards = [.. change.Changed.Select(c => Edited(CanvasItemCopy.Clone(Card(c.After.Id)!.Model), c.Before, c.After, now))];
        if (change.Action == AgentAction.Translate)
        {
            foreach (CanvasItem translated in cards)
            {
                // As the app's own Translate: the text turns to the side of its language.
                bool arabic = ScriptDriftGuard.IsPrimarilyArabic(translated.TextContent);
                translated.SetTextAlignment(arabic ? ItemTextAlignment.Right : ItemTextAlignment.Left, now);
                translated.SetMetadata((CardMetadata.Parse(translated.Metadata) with { Direction = arabic ? CardMetadata.RightToLeft : CardMetadata.LeftToRight }).ToJson(), now);
            }
        }

        if (change is { Action: AgentAction.Event, Source: { } calendar })
        {
            CanvasItem dates = CanvasItemCopy.Clone(Card(calendar.Id)!.Model);
            if (AgentTimes.WithEvent(dates.TextContent, change, clock) is not { } events)
            {
                return null;
            }

            dates.UpdateText(events, now);
            cards.Add(dates);
        }

        foreach (AgentCard added in change.Added)
        {
            CanvasItem beside = (change.Source is { } source ? Card(source.Id) : Card(chat))?.Model ?? board.Items[0].Model;
            (CanvasItemType type, string text) = change.Action is AgentAction.Timer or AgentAction.Reminder or AgentAction.Event
                ? AgentTimes.NewCard(change, clock) : (AgentText.ItemTypeOf(added.Type), AgentText.ToStored(added.Type, added.Text));
            CanvasItem made = NewCards.Create(board, beside, [new NewCard(type, added.Title, text, CodeLanguage: added.Type == AgentText.Code ? "plaintext" : null)], now)[0];
            cards.Add(CanvasItemCopy.With(made, id: added.Id));
        }

        return new CardGraphEdit(
            $"Agent: {change.Summary}", cards, [.. change.Removed.Select(c => c.Id)], [.. change.Linked.Select(l => CanvasConnection.Create(_pad, l.From.Id, l.To.Id, now))], []);
    }

    private static CanvasItem Edited(CanvasItem card, AgentCard before, AgentCard after, DateTimeOffset now)
    {
        if (after.Title != before.Title)
        {
            card.Rename(after.Title, now);
        }

        if (after.Text != before.Text)
        {
            card.UpdateText(AgentText.ToStored(after.Type, after.Text), now);
            AutoCodeLanguage.Follow(card, now);
        }

        if ((after.X, after.Y) != (before.X, before.Y))
        {
            card.MoveTo(after.X, after.Y, now);
        }

        if (after.Color != before.Color)
        {
            card.SetBackgroundColor(BoardCommandColors.ResolveHex(after.Color, "background"), now);
        }

        if (after.Folded != before.Folded)
        {
            card.SetCollapsed(after.Folded, now);
        }

        return card;
    }
}
