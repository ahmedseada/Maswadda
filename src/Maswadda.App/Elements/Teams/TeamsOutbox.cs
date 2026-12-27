using Maswadda.App.ViewModels;
using Maswadda.Application.Repositories;
using Maswadda.Application.Services;
using Maswadda.Application.Teams;
using System.Windows;

namespace Maswadda.App.Elements;

public enum TeamsSendState
{
    /// <summary>It is in the chat.</summary>
    Sent,
    Sending,

    /// <summary>Microsoft did not take it, or it never left this PC.</summary>
    Failed,

    /// <summary>It left and no answer came.</summary>
    Unsure
}

/// <summary>A message on the card: one of the chat, or one that the user sends.</summary>
public sealed class TeamsMessageRow : ObservableObject
{
    private TeamsMessage _message;
    private TeamsSendState _state;
    private string _problem = string.Empty;
    private bool _showsWho = true;

    public TeamsMessageRow(TeamsMessage message, TeamsSendState state = TeamsSendState.Sent, string written = "", string account = "")
    {
        _message = message;
        _state = state;
        Written = written;
        Account = account;
    }

    /// <summary>What the user wrote, sign for sign, for a message that is sent from here.</summary>
    public string Written { get; }

    public TeamsMessage Message
    {
        get => _message;
        internal set
        {
            // The same content comes again with every refresh.
            if (value.Id != _message.Id || value.Kind != _message.Kind || value.IsEdited != _message.IsEdited || value.Text != _message.Text)
            {
                _message = value;
                OnPropertyChanged(string.Empty);
            }
        }
    }

    /// <summary>Who was signed in when it was written.</summary>
    public string Account { get; }

    public TeamsSendState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(string.Empty);
            }
        }
    }

    public IReadOnlyList<TeamsPart> Parts => _message.Parts;

    public bool IsMine => _message.IsMine;

    /// <summary>A quiet line in the middle: an event of the chat.</summary>
    public bool IsEvent => _message.Kind == TeamsMessageKind.Event;

    public bool IsFaint => _message.Kind != TeamsMessageKind.Message || State == TeamsSendState.Sending;

    public string TimeText
    {
        get
        {
            DateTimeOffset at = _message.At.ToLocalTime();
            string time = at.Date == DateTimeOffset.Now.Date ? $"{at:t}" : $"{at:d MMM} {at:t}";
            return _message.IsEdited ? $"{time} · edited" : time;
        }
    }

    public string From => _message.From;

    /// <summary>The first one of several by the same person in a row.</summary>
    public bool ShowsWho
    {
        get => _showsWho;
        internal set
        {
            if (SetProperty(ref _showsWho, value))
            {
                OnPropertyChanged(nameof(ShowsName));
            }
        }
    }

    public bool ShowsName => _showsWho && !IsMine && !IsEvent;

    public FlowDirection Direction => ScriptDriftGuard.IsPrimarilyArabic(_message.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string StateText => State switch
    {
        TeamsSendState.Sending => "Sending…",
        TeamsSendState.Failed => $"Not sent. {_problem}",
        TeamsSendState.Unsure => _problem,
        _ => string.Empty
    };

    public bool HasStateText => State != TeamsSendState.Sent;

    /// <summary>Only the user sends it again.</summary>
    public bool CanSendAgain => State is TeamsSendState.Failed or TeamsSendState.Unsure;

    public string ScreenText => IsEvent ? _message.Text : $"{(IsMine ? "You" : From)}, {TimeText}: {_message.Text} {StateText}".TrimEnd();

    internal void Set(TeamsSendState state, string problem = "")
    {
        _problem = problem;
        State = state;
    }
}

/// <summary>
/// What the user writes on one card for one chat: the text in the box and the messages on their way. It is in memory only, and
/// goes on while another pad is open. Used on the thread of the window.
/// </summary>
public sealed class TeamsOutbox(string chat)
{
    private readonly List<TeamsMessageRow> _rows = [];
    private Task _last = Task.CompletedTask;

    public string Draft { get; set; } = string.Empty;

    /// <summary>Not in the chat yet, in the order they were written.</summary>
    public IReadOnlyList<TeamsMessageRow> Rows => _rows;

    /// <summary>A message arrived; the row is not in <see cref="Rows"/> any more.</summary>
    public event Action<TeamsMessageRow, TeamsMessage>? Arrived;

    /// <summary>A message left and no answer came: look in the chat for it.</summary>
    public event Action<TeamsMessageRow>? Lost;

    public TeamsMessageRow Add(string text, string account, DateTimeOffset now)
    {
        var row = new TeamsMessageRow(new TeamsMessage(string.Empty, now, account, true, TeamsMessageKind.Message, false, TeamsText.FromText(text)), TeamsSendState.Sending, text, account);
        _rows.Add(row);
        return row;
    }

    /// <summary>Sends the message once, after the ones before it.</summary>
    public Task SendAsync(ITeamsPort port, TeamsMessageRow row)
    {
        row.Set(TeamsSendState.Sending);
        return _last = AfterAsync(_last);

        async Task AfterAsync(Task before)
        {
            await before;
            if (!_rows.Contains(row))
            {
                return;
            }

            RepositoryResult<TeamsMessage> result;
            try
            {
                result = await Task.Run(() => port.SendAsync(chat, row.Written, row.Account));
            }
            catch (Exception ex)
            {
                // Whatever it was, the message may have left: say so, and send nothing again.
                result = new RepositoryResult<TeamsMessage>(null, RepositoryProblem.Unsure, $"Something went wrong ({ex.GetType().Name}), so this may have been sent or not. Look in the chat before you send it again.");
            }

            if (result is { Problem: RepositoryProblem.None, Value: { } message })
            {
                Take(row, message);
            }
            else if (result.Problem == RepositoryProblem.Unsure)
            {
                row.Set(TeamsSendState.Unsure, result.Message);
                Lost?.Invoke(row);
            }
            else
            {
                row.Set(TeamsSendState.Failed, result.Message);
            }
        }
    }

    public void Remove(TeamsMessageRow row) => _rows.Remove(row);

    /// <summary>The message is in the chat.</summary>
    public void Take(TeamsMessageRow row, TeamsMessage message)
    {
        if (_rows.Remove(row))
        {
            row.Set(TeamsSendState.Sent);
            Arrived?.Invoke(row, message);
        }
    }
}

/// <summary>The outboxes of all cards, by card, chat and account, while the app runs.</summary>
public sealed class TeamsOutboxes
{
    private readonly Dictionary<(Guid Card, string Chat, string Account), TeamsOutbox> _all = [];

    public TeamsOutbox Of(Guid card, string chat, string account)
    {
        if (!_all.TryGetValue((card, chat, account), out TeamsOutbox? outbox))
        {
            _all[(card, chat, account)] = outbox = new TeamsOutbox(chat);
        }

        return outbox;
    }
}
