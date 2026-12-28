using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Emoji;
using Maswadda.App.ViewModels;
using Maswadda.Application.AppExport;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.AppWindows;

/// <summary>One card or one pad in a window of its own: a view of the real pad, which for a card shows only that card.</summary>
public sealed class AppWindowViewModel : ObservableObject, IDisposable
{
    /// <summary>What belongs to the card's place on the pad has no meaning in a window that shows only the card.</summary>
    private static readonly HashSet<string> OnlyOnAPad = new(StringComparer.Ordinal)
    {
        "card.fold", "card.connect", "card.frameless", "card.front", "card.back", "card.minimal", "card.duplicate"
    };

    private const double LeastOpacity = 0.3;

    private readonly AppWindowServices _services;
    private readonly AppWindowsHost _host;
    private readonly INotificationCenter _notifications;
    private readonly ISettingsService? _appSettings;
    private readonly Dictionary<string, ICommand> _shortcuts;
    private AppWindowSettings _settings;
    private CanvasItemViewModel? _card;
    private BitmapSource? _icon;
    private string? _notice;
    private bool _isLoading = true;
    private bool _startsWithWindows;

    internal AppWindowViewModel(AppTarget target, AppWindowServices services, AppWindowsHost host, AppWindowSettings settings)
    {
        Target = target;
        _services = services;
        _host = host;
        _settings = settings;
        _notifications = services.GetRequiredService<INotificationCenter>();
        _appSettings = services.GetService<ISettingsService>();
        Notifications = _notifications as NotificationCenterViewModel;
        Board = services.Board;
        Dialog = services.Dialog;
        Preview = services.Preview;
        Board.Items.CollectionChanged += OnItemsChanged;
        Board.PropertyChanged += OnBoardChanged;
        Preview.PropertyChanged += OnPreviewChanged;
        Preview.SpawnTextCardRequested += OnSpawnTextCard;
        if (_appSettings is not null)
        {
            _appSettings.SettingsChanged += OnAppSettingsChanged;
        }

        if (IsCard)
        {
            // The one card of an exported app is all there is, so it cannot be deleted either.
            Board.ShowsPanels = false;
            Board.HidesAction = a => OnlyOnAPad.Contains(a.Id) || a.Id.StartsWith(OpenAsAppActions.Prefix, StringComparison.Ordinal) || (_host.IsExported && a.Id == ShortcutCatalog.Delete);
        }

        CreateElementCommand = new AsyncRelayCommand<ElementDefinition>(CreateAsync, onError: ex => Report("Create Element", ex));
        ToggleElementsToolbarLayoutCommand = new AsyncRelayCommand(ToggleToolbarLayoutAsync, onError: ex => Report("Elements Toolbar Layout", ex));
        _shortcuts = new(StringComparer.Ordinal)
        {
            [ShortcutCatalog.Undo] = Board.UndoCommand,
            [ShortcutCatalog.Redo] = Board.RedoCommand,
            [ShortcutCatalog.Rename] = Board.RenamePrimaryCommand,
            [ShortcutCatalog.Copy] = Board.CopyPlainCommand,
            [ShortcutCatalog.CopyFormatted] = Board.CopyFormattedCommand,
            [ShortcutCatalog.Format] = Board.FormatSelectedCommand,
            [ShortcutCatalog.Bold] = Board.TogglePrimaryBoldCommand,
            [ShortcutCatalog.Italic] = Board.TogglePrimaryItalicCommand,
            [ShortcutCatalog.Paste] = new AsyncRelayCommand(() => PasteAsync(clean: false), onError: ex => Report("Paste", ex)),
            [ShortcutCatalog.PasteClean] = new AsyncRelayCommand(() => PasteAsync(clean: true), onError: ex => Report("Paste Clean Text", ex))
        };
        if (IsPad)
        {
            _shortcuts[ShortcutCatalog.SelectAll] = Board.SelectAllCommand;
            _shortcuts[ShortcutCatalog.Delete] = Board.DeleteSelectedCommand;
            _shortcuts[ShortcutCatalog.Duplicate] = Board.DuplicateSelectedCommand;
            _shortcuts[ShortcutCatalog.Frameless] = Board.ToggleSelectedFramelessCommand;
            _shortcuts[ShortcutCatalog.Fit] = Board.FitToContentCommand;
            _shortcuts[ShortcutCatalog.FitSelection] = Board.FitSelectionCommand;
            _shortcuts[ShortcutCatalog.ZoomIn] = Board.ZoomInCommand;
            _shortcuts[ShortcutCatalog.ZoomOut] = Board.ZoomOutCommand;
            _shortcuts[ShortcutCatalog.NewNote] = new AsyncRelayCommand(() => CreateAsync(ElementRegistry.Default.Get(CanvasItemType.Text)), onError: ex => Report("Create Note", ex));
        }
    }

    public AppTarget Target { get; }

    public bool IsCard => Target.Kind == AppTargetKind.Card;

    public bool IsPad => Target.Kind == AppTargetKind.Pad;

    public BoardViewModel Board { get; }

    public DialogViewModel Dialog { get; }

    public QuickPreviewViewModel Preview { get; }

    public NotificationCenterViewModel? Notifications { get; }

    /// <summary>The card this window shows; null for a pad, and while the card is read or gone.</summary>
    public CanvasItemViewModel? Card
    {
        get => _card;
        private set
        {
            CanvasItemViewModel? before = _card;
            if (!SetProperty(ref _card, value))
            {
                return;
            }

            if (before is not null)
            {
                before.PropertyChanged -= OnCardChanged;
            }

            if (value is not null)
            {
                value.PropertyChanged += OnCardChanged;
            }

            NotifyName();
        }
    }

    public string Name => _settings.Name ?? (IsCard ? Card?.Title : Board.ActiveBoard?.Title) ?? "Maswadda";

    public FlowDirection NameDirection => Maswadda.Application.Services.ScriptDriftGuard.IsPrimarilyArabic(Name) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public BitmapSource? Icon
    {
        get => _icon;
        private set => SetProperty(ref _icon, value);
    }

    /// <summary>Said instead of the content: the card or pad was deleted.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        internal set => SetProperty(ref _isLoading, value);
    }

    public bool IsOnTop => _settings.IsOnTop;

    /// <summary>From <see cref="LeastOpacity"/>, so that a window can always be found, to 1 for a solid one.</summary>
    public double Opacity => _settings.Opacity is >= LeastOpacity and < 1 ? _settings.Opacity : 1;

    public bool RemembersPlace => !_settings.ForgetsPlace;

    public AppWindowPlace? Place => RemembersPlace ? _settings.Place : null;

    public bool HasToolbar => IsPad && _settings.HasToolbar;

    // What the elements toolbar asks for. Its search and voice note belong to the full window.
    public IReadOnlyList<object> ElementsToolbarEntries => _host.IsExported ? [.. ElementRegistry.Default.SliderEntries.Where(e => ExportRules.Goes(e.Type) && ExportRules.WhatGoes(e.Type) is null)]
        : IsElementsToolbarGrouped ? ElementRegistry.Default.GroupedSliderEntries : ElementRegistry.Default.SliderEntries;

    public bool IsElementsToolbarGrouped => _appSettings?.Current.ElementsToolbarLayout == ElementsToolbarLayout.Grouped;

    public ICommand CreateElementCommand { get; }

    public ICommand ToggleElementsToolbarLayoutCommand { get; }

    public ICommand? OpenAddElementCommand => null;

    public ICommand? ToggleVoiceRecordingCommand => null;

    public bool IsRecording => false;

    public string? VoiceButtonLabel => null;

    /// <summary>The icon or the name is another one: the taskbar and the shortcuts follow.</summary>
    public event EventHandler? IdentityChanged;

    /// <summary>The user closes the window from its menu.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The menu of the window. An exported app writes nothing outside its folder, so it has no shortcuts, and there is no Maswadda to go to.</summary>
    public IReadOnlyList<SidebarAction> Menu() =>
    [
        new SidebarAction("Name…", Do("Window Name", AskNameAsync)),
        new SidebarAction("Icon", Children:
        [
            new SidebarAction(IsCard ? "The Card's Icon" : "The Pad's Icon", Do("Window Icon", () => ChangeAsync(s => s with { Icon = AppIconKind.Own }, icon: true)), IsChecked: _settings.Icon == AppIconKind.Own),
            new SidebarAction("Emoji…", Do("Window Icon", AskEmojiAsync), IsChecked: _settings.Icon == AppIconKind.Emoji),
            new SidebarAction("Picture…", Do("Window Icon", AskPictureAsync), IsChecked: _settings.Icon == AppIconKind.Picture)
        ]),
        SidebarAction.Separator,
        new SidebarAction("Always on Top", Do("Always on Top", () => ChangeAsync(s => s with { IsOnTop = !s.IsOnTop })), IsChecked: IsOnTop),
        new SidebarAction("See-through", Children: [.. ((double[])[1, 0.85, 0.7, 0.5, LeastOpacity]).Select(SeeThrough)]),
        new SidebarAction("Remember Size and Place", Do("Remember Size and Place", () => ChangeAsync(s => s with { ForgetsPlace = !s.ForgetsPlace, Place = null })), IsChecked: RemembersPlace),
        .. IsPad
            ? (SidebarAction[])[new SidebarAction("Insert Toolbar", Do("Insert Toolbar", () => ChangeAsync(s => s with { HasToolbar = !s.HasToolbar })), IsChecked: HasToolbar)]
            : [],
        SidebarAction.Separator,
        .. _host.IsExported ? [] : (SidebarAction[])
        [
            new SidebarAction("Create Desktop Shortcut", Do("Desktop Shortcut", CreateShortcutAsync)),
            new SidebarAction("Start with Windows", Do("Start with Windows", ToggleStartupAsync), IsChecked: _startsWithWindows),
            ExportAction(),
            SidebarAction.Separator,
            new SidebarAction(IsCard ? "Show on the Pad" : "Show in Maswadda", Do("Show on the Pad", () => _host.ShowInFullWindowAsync(this)))
        ],
        new SidebarAction("Close", new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty)), Gesture: "Alt+F4")
    ];

    public void Dispose()
    {
        Board.Items.CollectionChanged -= OnItemsChanged;
        Board.PropertyChanged -= OnBoardChanged;
        Preview.PropertyChanged -= OnPreviewChanged;
        Preview.SpawnTextCardRequested -= OnSpawnTextCard;
        if (_appSettings is not null)
        {
            _appSettings.SettingsChanged -= OnAppSettingsChanged;
        }

        Card = null;
        _services.Dispose();
    }

    /// <summary>The pad is there: finds the card and draws the icon.</summary>
    internal async Task ShowAsync(BoardSnapshot snapshot)
    {
        Board.LoadSnapshot(snapshot);
        FindCard();
        IsLoading = false;
        Notice = null;
        NotifyName();
        Icon = await DrawIconAsync();
        IdentityChanged?.Invoke(this, EventArgs.Empty);
        _startsWithWindows = _settings.StartupShortcut is { } file && await Task.Run(() => File.Exists(file));
    }

    internal void SayGone(string notice)
    {
        IsLoading = false;
        Notice = notice;
    }

    internal void ComeBack() => Notice = null;

    internal Task PinAsync() => IsOnTop ? Task.CompletedTask : ChangeAsync(s => s with { IsOnTop = true });

    internal Task RememberPlaceAsync(AppWindowPlace place) => RemembersPlace ? ChangeAsync(s => s with { Place = place }) : Task.CompletedTask;

    /// <summary>Esc: closes what is open over the content, or ends the typing.</summary>
    internal void Escape()
    {
        if (Dialog.IsOpen)
        {
            Dialog.Cancel();
        }
        else if (Preview.IsOpen)
        {
            Preview.Close();
        }
        else if (Board.IsConnectMode)
        {
            Board.CancelConnectMode();
        }
        else
        {
            _ = Board.CommitAllEditsAsync();
            if (IsPad)
            {
                Board.ClearSelection();
            }
        }
    }

    internal bool TryRunShortcut(Key key, ModifierKeys modifiers, bool isTyping, bool inCardEditor)
    {
        if (ShortcutCatalog.Resolve(key, modifiers, isTyping, inCardEditor, Board.HasSelection) is not { } shortcut || !_shortcuts.TryGetValue(shortcut.Id, out ICommand? command))
        {
            return false;
        }

        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        return true;
    }

    /// <summary>The menu's commands act on the selected card, which here is always the one that is shown.</summary>
    internal void SelectCard()
    {
        if (Card is { IsSelected: false } card)
        {
            Board.SelectItem(card, additive: false);
        }
    }

    private SidebarAction SeeThrough(double opacity) => new(
        opacity == 1 ? "Off" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(1 - opacity) * 100:0} %"),
        Do("See-through", () => ChangeAsync(s => s with { Opacity = opacity })), IsChecked: Opacity == opacity);

    private SidebarAction ExportAction() => IsCard && Card is { } card && ExportRules.WhyNot(card.ItemType) is { } why
        ? new SidebarAction($"Export as App: not for this card, {why}", IsEnabled: false)
        : new SidebarAction("Export as App…", Do("Export as App", () => _host.ExportAsync(Target)));

    private AsyncRelayCommand Do(string what, Func<Task> work) => new(work, onError: ex => Report(what, ex));

    private void Report(string what, Exception ex) => _notifications.ReportCrash(what, ex);

    private void FindCard()
    {
        if (IsCard)
        {
            Card = Board.Items.FirstOrDefault(i => i.Id == Target.Id);
            SelectCard();
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (IsCard && !IsLoading && Card is { } card && !Board.Items.Contains(card))
        {
            Card = null;
            _host.LookForCard(this); // converted, moved to another pad or deleted
        }
        else if (IsCard && !IsLoading && Card is null && Board.Items.Any(i => i.Id == Target.Id))
        {
            FindCard();
            ComeBack();
        }
    }

    internal bool TryFindCard()
    {
        FindCard();
        return Card is not null;
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CanvasItemViewModel.Title))
        {
            NotifyName();
        }
    }

    private void OnBoardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardViewModel.ActiveBoard) or nameof(BoardViewModel.BoardTitle))
        {
            NotifyName();
        }
    }

    /// <summary>A small window has no room for a popup over its content.</summary>
    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QuickPreviewViewModel.IsOpen) && Preview.IsOpen)
        {
            Preview.IsExpandedFullSize = true;
        }
    }

    private void OnAppSettingsChanged(AppSettings settings) =>
        _ = _services.GetRequiredService<IUiDeliveryBus>().RunOnUiAsync(() =>
        {
            OnPropertyChanged(nameof(IsElementsToolbarGrouped));
            OnPropertyChanged(nameof(ElementsToolbarEntries));
        });

    private async void OnSpawnTextCard(object? sender, SpawnCardFromPreviewRequest request)
    {
        try
        {
            Point center = Board.GetViewportCenterWorld();
            if (await Board.CreateTextNoteWithContentAsync(center.X - 140, center.Y - 80, request.Title, request.Content, select: IsPad) is { } card && request.IsRightToLeft)
            {
                card.ApplyDirectionFromText(request.Content);
            }
        }
        catch (Exception ex)
        {
            Report("Add a Card", ex);
        }
    }

    private void NotifyName()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(NameDirection));
        if (Icon is not null)
        {
            IdentityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task ChangeAsync(Func<AppWindowSettings, AppWindowSettings> change, bool icon = false)
    {
        _settings = change(_settings);
        OnPropertyChanged(nameof(IsOnTop));
        OnPropertyChanged(nameof(Opacity));
        OnPropertyChanged(nameof(HasToolbar));
        NotifyName();
        await _host.Settings.SaveAsync(Target, _settings);
        if (icon)
        {
            Icon = await DrawIconAsync();
            IdentityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<BitmapSource> DrawIconAsync()
    {
        BitmapSource? chosen = _settings.Icon switch
        {
            AppIconKind.Emoji when _settings.Emoji is { } emoji => await AppIcons.DrawEmojiAsync(emoji),
            AppIconKind.Picture => await _host.Icons.ReadPictureAsync(Target),
            _ => null
        };
        return chosen ?? AppIcons.Draw(
            _host.FindShape(IsCard ? Card?.Definition.IconKey ?? "IconNote" : "IconPad") ?? _host.FindShape("IconApp") ?? Geometry.Empty,
            (Color)ColorConverter.ConvertFromString(IsCard ? Card?.BadgeColor ?? "#475569" : "#4F46E5"));
    }

    private async Task AskNameAsync()
    {
        string? name = await Dialog.PromptAsync("Window name", IsCard ? "Only for this window; the card keeps its title. Empty: the card's title." : "Only for this window; the pad keeps its name. Empty: the pad's name.", _settings.Name ?? string.Empty, Name);
        if (name is not null)
        {
            string clean = name.ReplaceLineEndings(" ").Trim();
            await ChangeAsync(s => s with { Name = clean.Length == 0 ? null : clean[..Math.Min(clean.Length, 120)] });
        }
    }

    private async Task AskEmojiAsync()
    {
        if (await Dialog.PromptAsync("Emoji as the icon", "Type or paste one emoji. The Windows key and . open the list.", _settings.Emoji ?? string.Empty, "Emoji") is not { } text)
        {
            return;
        }

        if (EmojiRules.Split(text)?.Where(p => p.IsEmoji).Select(p => p.Text).FirstOrDefault() is not { } emoji)
        {
            _notifications.Publish("No emoji there", "The icon stays as it is.", ToastSeverity.Warning);
            return;
        }

        await ChangeAsync(s => s with { Icon = AppIconKind.Emoji, Emoji = emoji }, icon: true);
    }

    private async Task AskPictureAsync()
    {
        if (_host.PickFile("Choose the picture for the icon", "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.webp") is not { } file)
        {
            return;
        }

        try
        {
            await _host.Icons.KeepPictureAsync(Target, file);
            await ChangeAsync(s => s with { Icon = AppIconKind.Picture }, icon: true);
        }
        catch (InvalidDataException ex)
        {
            _notifications.Publish("Icon", ex.Message, ToastSeverity.Warning);
        }
    }

    private async Task CreateShortcutAsync()
    {
        await _host.Shortcuts.CreateOnDesktopAsync(Target, Name, await WriteIconAsync());
        _notifications.Publish("Shortcut created", $"“{Name}” is on your desktop.", ToastSeverity.Success);
    }

    private async Task ToggleStartupAsync()
    {
        if (_settings.StartupShortcut is { } made && _startsWithWindows)
        {
            await AppShortcuts.DeleteAsync(made);
            _startsWithWindows = false;
            await ChangeAsync(s => s with { StartupShortcut = null });
            return;
        }

        string file = await _host.Shortcuts.CreateInStartupAsync(Target, Name, await WriteIconAsync());
        _startsWithWindows = true;
        await ChangeAsync(s => s with { StartupShortcut = file });
        _notifications.Publish("Starts with Windows", $"“{Name}” opens when you sign in. Its shortcut is in Windows' Startup folder.", ToastSeverity.Success);
    }

    internal async Task<string> WriteIconAsync() => await _host.Icons.WriteAsync(Target, Icon ??= await DrawIconAsync());

    private async Task PasteAsync(bool clean)
    {
        // What has the focus or is selected takes what is meant for it, as on a pad.
        object? card = (Keyboard.FocusedElement is DependencyObject part ? ElementChrome.GetOwner(part) : null) ?? Board.PrimarySelectedItem;
        if (!clean && card is IPasteTarget target && await target.PasteAsync())
        {
            return;
        }

        if (IsPad)
        {
            Point center = Board.GetViewportCenterWorld();
            await Board.PasteAtAsync(center.X - 120, center.Y - 80, clean);
        }
    }

    private async Task CreateAsync(ElementDefinition? definition)
    {
        if (definition is not null && Board.HasActiveBoard)
        {
            await definition.CreateNewAsync(new ElementCreationContext(Board, Board.GetViewportCenterWorld(), Board.CreationServices!));
        }
    }

    private Task ToggleToolbarLayoutAsync() => _appSettings!.SaveAsync(_appSettings.Current with
    {
        ElementsToolbarLayout = IsElementsToolbarGrouped ? ElementsToolbarLayout.Free : ElementsToolbarLayout.Grouped
    });
}
