using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// What the Repository and Project cards share: one call at a time off the window's thread, the rows, the open row, the form,
/// and changes that go through <see cref="RepositoryControl"/> only while the user allows them on this card. Answers live in
/// this object until the card or the pad closes.
/// </summary>
public abstract class RepositoryCardViewModel<TCore> : CoreElementViewModel<TCore>
    where TCore : class, IPersistedElementCore
{
    /// <summary>A task or note takes the start of the text; the rest stays behind its address.</summary>
    public const int MaxCopiedText = 2_000;

    private readonly IDateTimeProvider _clock;
    private CancellationTokenSource? _call;
    private CancellationTokenSource? _change;
    private RepositoryDetailsViewModel? _open;
    private RepositoryForm? _form;
    private RepositoryProblem _problem;

    protected RepositoryCardViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _clock = GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;
        Changes = GetAppService<RepositoryControl>();
        BackCommand = new RelayCommand(CloseItem, onError: OnError);
        CancelCommand = new RelayCommand(Cancel, onError: OnError);
        OpenInBrowserCommand = new RelayCommand(() => { if (Open is { } open) { OpenAddress(open.Row.Item.WebAddress); } }, onError: OnError);
        OpenSettingsCommand = new RelayCommand(
            () => GetAppService<SettingsViewModel>()?.OpenAt(
                Repository is { Site.IsOwnServer: true } own && own.Server != OwnGitLab ? nameof(AppSettings.GitLabServer) : SettingsCatalog.SetTokenActionOf(Repository?.Site ?? RepositoryService.GitHub)), onError: OnError);
        MakeNoteCommand = new AsyncRelayCommand(() => MakeAsync(asTask: false), onError: OnError);
        MakeTaskCommand = new AsyncRelayCommand(() => MakeAsync(asTask: true), onError: OnError);
        ToggleControlCommand = new RelayCommand(ToggleControl, onError: OnError);
        CommentCommand = new RelayCommand(
            () => Form = CanComment ? new RepositoryForm(RepositoryActionKind.Comment, $"Comment on {Open!.Heading.ToLowerInvariant()}", "Send…") : Form, onError: OnError);
        SubmitFormCommand = new AsyncRelayCommand(SubmitFormAsync, onError: OnError);
        CloseFormCommand = new RelayCommand(() => Form = null, onError: OnError);
    }

    public ICommand BackCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand OpenInBrowserCommand { get; }

    public ICommand OpenSettingsCommand { get; }

    public ICommand MakeNoteCommand { get; }

    public ICommand MakeTaskCommand { get; }

    public ICommand ToggleControlCommand { get; }

    public ICommand CommentCommand { get; }

    public ICommand SubmitFormCommand { get; }

    public ICommand CloseFormCommand { get; }

    /// <summary>Opens an address in the browser; tests replace it. The addresses are made by <see cref="RepositoryAddress"/>.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    public ObservableCollection<RepositoryRowViewModel> Items { get; } = [];

    /// <summary>What the card is about, and what its changes go to; null until one is chosen.</summary>
    public abstract RepositoryAddress? Repository { get; }

    public string ServiceName => Repository?.ServiceName ?? string.Empty;

    /// <summary>What the service of this card calls its things.</summary>
    public RepositoryWords Words => Repository?.Words ?? RepositoryWords.For(RepositoryService.GitHub);

    public bool HasRepository => Repository is not null;

    public bool IsShown { get; private protected set; }

    /// <summary>Nothing was asked yet: the card shows its "Load" button.</summary>
    public bool IsWaiting => HasRepository && !IsShown && !IsLoading;

    public bool IsLoading { get; private set; }

    public bool IsFirstLoading => IsLoading && !IsShown;

    public bool IsEmpty => IsShown && !IsLoading && Items.Count == 0;

    public string EmptyText => HasMore ? "Nothing in this part. Click More to look further." : "Nothing here with these filters.";

    public bool HasMore => IsShown && Next is not null;

    public string Notice { get; private set; } = string.Empty;

    public bool HasNotice => Notice.Length > 0;

    /// <summary>A token may solve the problem.</summary>
    public bool CanOpenSettings => _problem is RepositoryProblem.NeedsToken or RepositoryProblem.TokenRefused or RepositoryProblem.NoAccess or RepositoryProblem.NotFound;

    public RepositoryDetailsViewModel? Open
    {
        get => _open;
        private protected set
        {
            if (SetProperty(ref _open, value))
            {
                OnOpenChanged();
                Notify(nameof(HasOpen), nameof(HasNoOpen));
                NotifyControl();
            }
        }
    }

    public bool HasOpen => Open is not null;

    public bool HasNoOpen => Open is null;

    public RepositoryForm? Form
    {
        get => _form;
        private protected set
        {
            _form = value;
            Notify(nameof(Form), nameof(HasForm));
            NotifyControl();
        }
    }

    public bool HasForm => Form is not null;

    /// <summary>Whether this card may change its repository. In memory only: it is never in the card's data.</summary>
    public RepositoryControlSwitch Control { get; } = new();

    public bool CanControl => Repository is { } repository && Changes?.CanControl(repository.Service) == true;

    public bool IsControlOn => CanControl && Control.IsOnFor(Repository);

    public bool IsChanging => _change is not null;

    public virtual bool CanComment => IsControlOn && HasOpen;

    protected CultureInfo Culture { get; } = CultureInfo.CurrentCulture;

    protected RepositoryControl? Changes { get; }

    /// <summary>Where the next part of the list starts; null at its end.</summary>
    protected string? Next { get; set; }

    /// <summary>The GitLab server that the user has typed in Settings, or null. No card can set one.</summary>
    protected string? OwnGitLab => GetAppService<ISettingsService>() is { } settings ? GitLabServers.OwnServerOf(settings.Current) : null;

    protected abstract Task SubmitFormAsync();

    /// <summary>Shows how it is after a change: the open row again, or the list with what is new.</summary>
    protected abstract Task ReadAgainAsync(RepositoryAddress repository, RepositoryAction action);

    protected virtual void OnOpenChanged()
    {
    }

    protected virtual void NotifyControl() => Notify(nameof(CanControl), nameof(IsControlOn), nameof(CanComment), nameof(IsChanging));

    protected virtual void NotifyShown() =>
        Notify(nameof(IsShown), nameof(IsWaiting), nameof(IsLoading), nameof(IsEmpty), nameof(EmptyText), nameof(HasMore), nameof(Notice), nameof(HasNotice), nameof(CanOpenSettings), nameof(IsFirstLoading));

    protected override void OnDisposing()
    {
        StopControl();
        Forget();
        base.OnDisposing();
    }

    /// <summary>Runs one call, off the UI thread, in place of the one before. Null when it was cancelled or is no longer wanted.</summary>
    protected async Task<RepositoryResult<T>?> CallAsync<T>(Func<CancellationToken, Task<RepositoryResult<T>>> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        _call?.Cancel();
        using var call = new CancellationTokenSource();
        _call = call;
        IsLoading = true;
        Say(string.Empty, RepositoryProblem.None);
        try
        {
            RepositoryResult<T> result = await Task.Run(() => ask(call.Token), call.Token);
            if (_call != call || IsDisposed)
            {
                return null;
            }

            Say(result.Message, result.Problem);
            return result;
        }
        catch (OperationCanceledException) when (call.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (_call == call)
            {
                _call = null;
                IsLoading = false;
                NotifyShown();
            }
        }
    }

    /// <summary>Puts a part of the list on the card. New rows move the older ones down, so a next part can start with rows that are already here.</summary>
    protected void AddRows(RepositoryPage page, string? start)
    {
        ArgumentNullException.ThrowIfNull(page);
        HashSet<string> known = [.. Items.Select(i => i.Item.Id)];
        foreach (RepositoryItem item in page.Items.Where(i => known.Add(i.Id)))
        {
            Items.Add(new RepositoryRowViewModel(item, Culture));
        }

        Next = page.Next == start ? null : page.Next;
    }

    protected void Select(RepositoryRowViewModel? row)
    {
        foreach (RepositoryRowViewModel other in Items)
        {
            other.IsSelected = other == row;
        }
    }

    /// <summary>Drops everything that was read.</summary>
    protected virtual void Forget()
    {
        _call?.Cancel();
        _call = null;
        IsLoading = false;
        IsShown = false;
        Next = null;
        Notice = string.Empty;
        _problem = RepositoryProblem.None;
        if (Items.Count > 0)
        {
            Items.Clear();
        }

        Open = null;
        Form = null;
    }

    protected void Tell(string notice) => Say(notice, RepositoryProblem.None);

    protected void OnError(Exception ex) => Notifications.ReportCrash(Definition.DisplayName, ex);

    protected void AddControlAction(ActionList actions, string label)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (CanControl)
        {
            actions.Add(new ActionDescriptor("repository.control", $"Allow Changes to {label}", ToggleControlCommand)
            {
                Group = ActionGroups.Element, Order = 1, Placement = ActionPlacement.ContextMenu, IsChecked = IsControlOn,
                ToolTip = "For this card only, until its pad closes. Maswadda asks before each change"
            });
        }
    }

    /// <summary>Another repository on the card, from wherever that came, starts without permission.</summary>
    protected virtual void CheckControl()
    {
        if (!Control.IsOnFor(Repository))
        {
            Control.TurnOff();
        }

        NotifyControl();
    }

    protected virtual void StopControl()
    {
        Control.TurnOff();
        _change?.Cancel();
        Form = null;
    }

    protected AsyncRelayCommand ChangeCommand(Func<RepositoryAction> action) => new(() => ChangeAsync(action()), onError: OnError);

    /// <summary>One change at a time on a card. True when it is done.</summary>
    protected async Task<bool> ChangeAsync(RepositoryAction action)
    {
        if (Repository is not { } repository || Changes is not { } control || _change is not null || IsDisposed)
        {
            return false;
        }

        using var change = new CancellationTokenSource();
        _change = change;
        Say(string.Empty, RepositoryProblem.None);
        NotifyControl();
        RepositoryResult<RepositoryDone> result;
        try
        {
            result = await Task.Run(() => control.RunAsync(Control, repository, action, AskAsync, change.Token), change.Token);
        }
        catch (OperationCanceledException) when (change.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _change = null;
            if (!IsDisposed)
            {
                NotifyControl();
            }
        }

        // The answer also counts when the card is gone meanwhile: the user was told that it would be sent.
        if (result.Value is { } done)
        {
            Notifications.Publish(repository.Label, done.Message, done.WasDoneBefore ? ToastSeverity.Info : ToastSeverity.Success, NotificationCategory.Feature);
            if (!IsDisposed && Repository == repository)
            {
                await ReadAgainAsync(repository, action);
            }

            return true;
        }

        if (!IsDisposed && result.Problem != RepositoryProblem.None)
        {
            Say(result.Message, result.Problem);
        }

        return false;
    }

    private async Task<bool> AskAsync(RepositoryPlan plan, CancellationToken ct)
    {
        bool isAgreed = false;
        await DeliveryBus.RunOnUiAsync(
            async () => isAgreed = Tools?.Dialogs is { } dialogs && !IsDisposed && await dialogs.ConfirmAsync(plan.Title, plan.Message, plan.ConfirmLabel, "Cancel", DialogTone.Warning), ct).ConfigureAwait(false);
        return isAgreed;
    }

    private void ToggleControl()
    {
        if (IsControlOn)
        {
            Control.TurnOff();
            Form = null;
        }
        else if (CanControl)
        {
            Control.TurnOn(Repository!);
        }

        NotifyControl();
    }

    private void Cancel()
    {
        _call?.Cancel();
        _call = null;
        IsLoading = false;
        NotifyShown();
    }

    private void CloseItem()
    {
        Open = null;
        Select(null);
    }

    private void Say(string notice, RepositoryProblem problem)
    {
        Notice = notice;
        _problem = problem;
        NotifyShown();
    }

    /// <summary>Makes a card beside this one from the open row: the one way an answer gets into the pad, always by a click.</summary>
    private async Task MakeAsync(bool asTask)
    {
        if (Open is not { CanCopy: true } open || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        RepositoryItem item = open.Row.Item;
        string start = open.Details.Text;
        if (start.Length > MaxCopiedText)
        {
            start = $"{start[..(char.IsHighSurrogate(start[MaxCopiedText - 1]) ? MaxCopiedText - 1 : MaxCopiedText)]}…";
        }

        string text = $"{open.Row.Title}\n{open.Heading}\n{item.WebAddress}\n\n{start}".Trim();
        Point at = board.FreeSpotBeside(this, CanvasItemType.Text);
        await board.RunAsOneStepAsync($"Card from {Definition.DisplayName.ToLowerInvariant()}", async () =>
        {
            CanvasItemViewModel? card = await board.CreateElementAtAsync(CanvasItemType.Text, at.X, at.Y, title: open.Row.Title, textContent: text, enterEditMode: false);
            if (card is not null && asTask)
            {
                card.Model.SetTask(true, _clock.UtcNow);
                card.RefreshFromModel();
                await ((IElementHost)board).SaveElementAsync(card);
            }
        });
        Notifications.Publish("Card made", $"The title, address and start of the text were copied to a normal card. Nothing changed on {ServiceName}.", ToastSeverity.Success, NotificationCategory.Feature);
    }
}
