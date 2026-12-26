using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Mail: a folder of classic Outlook, read only. The large view is the preview window.</summary>
public sealed class MailElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Mail;
    public override string DisplayName => "Mail";
    public override string? SettingsKey => nameof(AppSettings.ShowOutlookMail);
    public override IReadOnlyList<string> OtherNames => ["email", "outlook", "inbox", "بريد", "رسائل"];
    public override string Description => "Reads the mail of classic Outlook, without sending, changing or keeping any of it";
    public override string BadgeColor => "#0369A1";
    public override string IconKey => "IconElementMail";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 26;
    public override Size DefaultSize => new(400, 460);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Mail/MailElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => MailElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new MailElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new MailElementViewModel(this, model, services);
}

/// <summary>One line of the mail list.</summary>
public sealed class MailRowViewModel : ObservableObject
{
    private bool _isSelected;

    public MailRowViewModel(OutlookMailHeader header, DateTime today, CultureInfo culture)
    {
        Header = header ?? throw new ArgumentNullException(nameof(header));
        Subject = header.Subject.Length == 0 ? "(no subject)" : header.Subject;
        Sender = header.Sender.Length == 0 ? "(no sender)" : header.Sender;
        DateText = header.Received.Date == today.Date ? header.Received.ToString("t", culture) : header.Received.ToString("d", culture);
        Details = $"{Subject}\n{Sender}\n{header.Received.ToString("f", culture)}{(header.IsUnread ? "\nUnread" : string.Empty)}";
    }

    public OutlookMailHeader Header { get; }

    public string Subject { get; }

    public string Sender { get; }

    public string DateText { get; }

    public string Details { get; }

    public bool IsUnread => Header.IsUnread;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>A folder in the choice, indented by its depth.</summary>
public sealed record MailFolderChoice(OutlookMailFolder? Folder, string Label)
{
    public static MailFolderChoice Inbox { get; } = new(null, "Inbox");

    public override string ToString() => Label;
}

/// <summary>The open message as the card shows it.</summary>
public sealed class MailMessageViewModel
{
    public MailMessageViewModel(OutlookMailMessage message, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(message);
        Subject = message.Subject.Length == 0 ? "(no subject)" : message.Subject;
        From = message.SenderAddress.Length == 0 || message.SenderAddress == message.Sender ? message.Sender : $"{message.Sender} <{message.SenderAddress}>";
        DateText = message.Received.ToString("f", culture);
        Body = message.Body;
        Attachments = message.Attachments.Count == 0 ? string.Empty : $"Attachments (open them in Outlook): {string.Join(", ", message.Attachments)}";
        Links = MailLink.Find(message.Body);
        IsCut = message.IsCut;
    }

    public string Subject { get; }

    public string From { get; }

    public string DateText { get; }

    public string Body { get; }

    public string Attachments { get; }

    public bool HasAttachments => Attachments.Length > 0;

    public IReadOnlyList<MailLink> Links { get; }

    public bool HasLinks => Links.Count > 0;

    public bool IsCut { get; }
}

/// <summary>
/// The Mail card. It asks Outlook only after a click on the card and only while its setting is on. What it reads lives in
/// this object until the card, the pad or the setting closes: the stored card, search, copies, the log and AI never get it.
/// </summary>
public sealed class MailElementViewModel : CoreElementViewModel<MailElementCore>
{
    /// <summary>A card holds a readable amount; the rest stays in Outlook.</summary>
    public const int MaxCopiedText = 20_000;

    private const int MaxReminderText = 1_000;

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly IOutlookMailPort? _outlook;
    private readonly ISettingsService? _settings;
    private readonly IDateTimeProvider _clock;
    private IReadOnlyList<MailFolderChoice> _folders = [];
    private MailFolderChoice _folder = MailFolderChoice.Inbox;
    private MailMessageViewModel? _message;
    private string _search = string.Empty;
    private string _shownSearch = string.Empty;
    private string _notice = string.Empty;
    private OutlookState? _state;
    private int? _next;
    private int _call;
    private bool _isLoading;

    public MailElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _outlook = GetAppService<IOutlookMailPort>();
        _settings = GetAppService<ISettingsService>();
        _clock = GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;
        ShowMailCommand = new AsyncRelayCommand(() => LoadAsync(mayStart: false), onError: OnError, allowReentrancy: true);
        OpenOutlookCommand = new AsyncRelayCommand(() => LoadAsync(mayStart: true), onError: OnError, allowReentrancy: true);
        ClearSearchCommand = new AsyncRelayCommand(ClearSearchAsync, onError: OnError, allowReentrancy: true);
        MoreCommand = new AsyncRelayCommand(LoadMoreAsync, onError: OnError);
        OpenMessageCommand = new AsyncRelayCommand<MailRowViewModel>(OpenMessageAsync, onError: OnError, allowReentrancy: true);
        BackCommand = new RelayCommand(CloseMessage, onError: OnError);
        OpenLinkCommand = new RelayCommand<MailLink>(link => { if (link is not null) { OpenAddress(link.Address); } }, onError: OnError);
        MakeNoteCommand = new AsyncRelayCommand(() => MakeAsync(CanvasItemType.Text, asTask: false), onError: OnError);
        MakeTaskCommand = new AsyncRelayCommand(() => MakeAsync(CanvasItemType.Text, asTask: true), onError: OnError);
        MakeReminderCommand = new AsyncRelayCommand(() => MakeAsync(CanvasItemType.Reminder, asTask: false), onError: OnError);
        if (_settings is not null)
        {
            _settings.SettingsChanged += OnSettingsChanged;
        }
    }

    /// <summary>Reads the folder again, from its newest message. A closed Outlook stays closed.</summary>
    public ICommand ShowMailCommand { get; }

    /// <summary>The user's click that may start Outlook.</summary>
    public ICommand OpenOutlookCommand { get; }

    public ICommand ClearSearchCommand { get; }

    public ICommand MoreCommand { get; }

    public ICommand OpenMessageCommand { get; }

    public ICommand BackCommand { get; }

    public ICommand OpenLinkCommand { get; }

    public ICommand MakeNoteCommand { get; }

    public ICommand MakeTaskCommand { get; }

    public ICommand MakeReminderCommand { get; }

    /// <summary>Opens an address in the browser; tests replace it.</summary>
    public Action<string> OpenAddress { get; set; } = address =>
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No default browser: nothing to open.
        }
    };

    public ObservableCollection<MailRowViewModel> Messages { get; } = [];

    public bool IsOn => _settings?.Current.ShowOutlookMail == true && _outlook is not null;

    public bool IsOff => !IsOn;

    public bool IsShown => IsOn && _state == OutlookState.Ok;

    /// <summary>Nothing was asked yet: the card shows its "Show mail" button.</summary>
    public bool IsWaiting => IsOn && !IsShown && !IsLoading;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                Notify(nameof(IsWaiting), nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => IsShown && !IsLoading && Messages.Count == 0 && _next is null;

    public string EmptyText => _shownSearch.Length == 0 ? "No mail in this folder." : $"No subject or sender with \"{_shownSearch}\".";

    public bool HasMore => IsShown && _next is not null;

    public bool CanOpenOutlook => _state == OutlookState.NotRunning;

    /// <summary>What went wrong in the last call; empty when it worked.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => Notice.Length > 0;

    public string Search
    {
        get => _search;
        set => SetProperty(ref _search, value ?? string.Empty);
    }

    public IReadOnlyList<MailFolderChoice> Folders
    {
        get => _folders;
        private set => SetProperty(ref _folders, value);
    }

    /// <summary>The folder on the card. Choosing another one stores the choice and reads it.</summary>
    public MailFolderChoice Folder
    {
        get => _folder;
        set
        {
            // The box sets null while its list changes.
            if (value is not null && value != _folder)
            {
                _ = ChooseFolderAsync(value);
            }
        }
    }

    public MailMessageViewModel? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                Notify(nameof(HasMessage), nameof(HasNoMessage));
            }
        }
    }

    public bool HasMessage => Message is not null;

    public bool HasNoMessage => Message is null;

    /// <summary>Keeps mail away from every AI feature, "Send to Agent" included.</summary>
    public override string? AiContextText => null;

    public override string ToPlainText() => string.Empty;

    public override string SearchText => Title;

    protected override string ContentName => "its chosen folder";

    protected override string? ClearNote => "No mail is touched.";

    protected override void StopWork()
    {
        base.StopWork();
        Forget();
        NotifyShown();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (IsOn)
        {
            actions.Add(new ActionDescriptor("mail.show", IsShown ? "Read Again" : "Show Mail", ShowMailCommand)
            {
                Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu, ToolTip = "Reads the newest mail of the folder from Outlook"
            });
        }
    }

    protected override void OnCoreReloaded()
    {
        MailElementData data = ElementCore.Data;
        _folder = data is { FolderId: { } id, StoreId: { } store }
            ? _folders.FirstOrDefault(f => f.Folder?.EntryId == id && f.Folder.StoreId == store) ?? new MailFolderChoice(new OutlookMailFolder(id, store, data.FolderName ?? string.Empty), data.FolderName ?? "Folder")
            : MailFolderChoice.Inbox;
        if (!_folders.Contains(_folder))
        {
            Folders = [_folder, .. _folders];
        }

        OnPropertyChanged(nameof(Folder));
    }

    protected override void OnDisposing()
    {
        if (_settings is not null)
        {
            _settings.SettingsChanged -= OnSettingsChanged;
        }

        Forget();
        base.OnDisposing();
    }

    /// <summary>Reads the folder from its newest message, then the names of the folders the first time.</summary>
    public async Task LoadAsync(bool mayStart)
    {
        if (await ReadPageAsync(0, mayStart) && !Folders.Any(f => f.Folder is { Depth: > 0 }) && _outlook is not null)
        {
            int call = _call;
            OutlookResult<IReadOnlyList<OutlookMailFolder>> folders = await _outlook.GetFoldersAsync();
            if (call == _call && !IsDisposed && IsOn && folders.Value is { } found)
            {
                Folders = [MailFolderChoice.Inbox, .. found.Select(f => new MailFolderChoice(f, new string(' ', f.Depth * 3) + f.Name))];
                OnCoreReloaded();
            }
        }
    }

    private Task LoadMoreAsync() => _next is { } next ? ReadPageAsync(next, mayStart: false) : Task.CompletedTask;

    private async Task<bool> ReadPageAsync(int start, bool mayStart)
    {
        if (!IsOn || _outlook is null || IsDisposed)
        {
            return false;
        }

        int call = ++_call;
        string search = start == 0 ? Search.Trim() : _shownSearch;
        IsLoading = true;
        OutlookResult<OutlookMailPage> result;
        try
        {
            result = await _outlook.GetPageAsync(_folder.Folder, search, start, mayStart);
        }
        finally
        {
            if (call == _call)
            {
                IsLoading = false;
            }
        }

        if (call != _call || IsDisposed || !IsOn)
        {
            return false;
        }

        Notice = result.Message;
        if (result.Value is { } page)
        {
            if (start == 0)
            {
                Messages.Clear();
                Message = null;
            }

            // New mail moves the older lines down, so a next part can start with lines that are already here.
            HashSet<string> known = [.. Messages.Select(m => m.Header.EntryId)];
            foreach (OutlookMailHeader header in page.Messages.Where(m => known.Add(m.EntryId)))
            {
                Messages.Add(new MailRowViewModel(header, _clock.UtcNow.LocalDateTime, _culture));
            }

            _next = page.Next;
            _shownSearch = search;
        }
        else if (start == 0)
        {
            Messages.Clear();
            Message = null;
            _next = null;
        }

        if (start == 0)
        {
            _state = result.State;
        }

        NotifyShown();
        return result.IsOk;
    }

    private async Task ClearSearchAsync()
    {
        Search = string.Empty;
        if (_shownSearch.Length > 0)
        {
            await LoadAsync(mayStart: false);
        }
    }

    private async Task ChooseFolderAsync(MailFolderChoice choice)
    {
        try
        {
            await ApplyAsync(core => core.SetFolder(choice.Folder?.EntryId, choice.Folder?.StoreId, choice.Folder?.Name));
            if (_state is not null)
            {
                await LoadAsync(mayStart: false);
            }
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    private async Task OpenMessageAsync(MailRowViewModel? row)
    {
        if (row is null || !IsOn || _outlook is null)
        {
            return;
        }

        int call = ++_call;
        IsLoading = true;
        OutlookResult<OutlookMailMessage> result;
        try
        {
            result = await _outlook.GetMessageAsync(row.Header);
        }
        finally
        {
            if (call == _call)
            {
                IsLoading = false;
            }
        }

        if (call != _call || IsDisposed || !IsOn)
        {
            return;
        }

        Notice = result.Message;
        if (result.Value is { } message)
        {
            Message = new MailMessageViewModel(message, _culture);
            foreach (MailRowViewModel other in Messages)
            {
                other.IsSelected = other == row;
            }
        }
    }

    private void CloseMessage()
    {
        Message = null;
        foreach (MailRowViewModel row in Messages)
        {
            row.IsSelected = false;
        }
    }

    /// <summary>Makes a card beside this one from the open message: the one way mail gets into the pad, always by a click.</summary>
    private async Task MakeAsync(CanvasItemType type, bool asTask)
    {
        if (Message is not { } message || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        string text = type == CanvasItemType.Reminder
            ? ReminderText(message)
            : Cut($"{message.Subject}\n\n{message.Body}".Trim(), MaxCopiedText);
        Point at = board.FreeSpotBeside(this, type);
        await board.RunAsOneStepAsync("Card from mail", async () =>
        {
            CanvasItemViewModel? card = await board.CreateElementAtAsync(type, at.X, at.Y, title: message.Subject, textContent: text, enterEditMode: false);
            if (card is not null && asTask)
            {
                card.Model.SetTask(true, _clock.UtcNow);
                card.RefreshFromModel();
                await ((IElementHost)board).SaveElementAsync(card);
            }
        });
        Notifications.Publish("Card made", "The subject and text were copied to a normal card. The mail in Outlook did not change.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private string ReminderText(MailMessageViewModel message) =>
        ReminderElementCore.CreateNew(Cut($"{message.Subject}\n{message.Body}".Trim(), MaxReminderText), _clock).Save();

    private static string Cut(string text, int max) =>
        text.Length <= max ? text : $"{text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)]}…";

    private void OnSettingsChanged(AppSettings settings) => _ = DeliveryBus.RunOnUiAsync(() =>
    {
        if (!IsDisposed && !IsOn)
        {
            Forget();
        }

        NotifyShown();
    });

    /// <summary>Drops everything that was read.</summary>
    private void Forget()
    {
        _call++;
        _state = null;
        _next = null;
        _shownSearch = string.Empty;
        _isLoading = false;
        Search = string.Empty;
        Notice = string.Empty;
        Messages.Clear();
        Message = null;
        _folders = [_folder];
    }

    private void NotifyShown() =>
        Notify(nameof(IsOn), nameof(IsOff), nameof(IsShown), nameof(IsWaiting), nameof(IsLoading), nameof(IsEmpty), nameof(EmptyText), nameof(HasMore), nameof(CanOpenOutlook), nameof(Folders), nameof(Folder));

    private void OnError(Exception ex) => Notifications.ReportCrash("Mail", ex);
}
