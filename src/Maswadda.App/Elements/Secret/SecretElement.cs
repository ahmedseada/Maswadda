using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.CanvasLayer;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Security;

namespace Maswadda.App.Elements;

/// <summary>Secret: a labelled value encrypted with the Windows account (DPAPI), masked, revealed on demand.</summary>
public sealed class SecretElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Secret;
    public override string DisplayName => "Secret";
    public override IReadOnlyList<string> OtherNames => ["password", "key", "token", "كلمة مرور", "كلمة السر", "سر"];
    public override string Description => "Masked value (password, API key) encrypted with your Windows account; copying clears the clipboard after 30 s";
    public override string BadgeColor => "#B45309";
    public override string IconKey => "IconElementSecret";
    public override ElementCategory Category => ElementCategory.Data;
    public override int SliderOrder => 30;
    public override Size DefaultSize => new(300, 168);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Secret/SecretElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => SecretElementCore.Load(storedText);

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new SecretElementViewModel(this, model, services);

    /// <summary>A new secret opens with its value box ready for typing.</summary>
    public override async Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        CanvasItemViewModel? created = await base.CreateNewAsync(context);
        if (created is SecretElementViewModel secret)
        {
            secret.BeginSetValue();
        }

        return created;
    }
}

/// <summary>
/// Secret element: the value is stored only encrypted (<see cref="ISecretProtector"/>), shown masked, revealed per view
/// (the card and the popup each have their own eye toggle) and copied to the clipboard outside clipboard history, which
/// is cleared after the configured delay if it still holds the secret. Excluded from search and AI context; Copy plain is
/// always masked and Copy with format is masked unless a view has the value revealed.
/// </summary>
public sealed class SecretElementViewModel : CoreElementViewModel<SecretElementCore>, IPasteTarget
{
    private ISecretProtector? _protector;
    private ISecretClipboard? _clipboard;
    private Func<TimeSpan, CancellationToken, Task> _delay = Task.Delay;
    private CancellationTokenSource? _clipboardClear;
    private string _label = SecretElementCore.DefaultLabel;
    private bool _isEditingValue;
    private string? _statusText;
    private bool _statusIsError;
    private string? _revealError;
    private int _revealers;

    public SecretElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        BeginSetValueCommand = new RelayCommand(BeginSetValue, onError: ex => Notifications.ReportCrash("Secret", ex));
        SaveValueCommand = new AsyncRelayCommand(SaveValueAsync, onError: ex => Notifications.ReportCrash("Save Secret", ex));
        CancelSetValueCommand = new RelayCommand(() => IsEditingValue = false);
        CopyValueCommand = new RelayCommand(CopyValue, () => HasValue, ex => Notifications.ReportCrash("Copy Secret", ex));
        SetClipboardClearCommand = new AsyncRelayCommand<string>(SetClipboardClearAsync, onError: ex => Notifications.ReportCrash("Secret", ex));
    }

    public ICommand BeginSetValueCommand { get; }

    /// <summary>Encrypts and saves the typed value (parameter: the value, or the PasswordBox holding it).</summary>
    public ICommand SaveValueCommand { get; }

    public ICommand CancelSetValueCommand { get; }

    /// <summary>Copies the decrypted value (never via Copy plain), outside clipboard history, cleared after the delay.</summary>
    public ICommand CopyValueCommand { get; }

    /// <summary>Sets the clipboard clear delay in seconds (parameter: "15", "30", "60" or "0" for never).</summary>
    public ICommand SetClipboardClearCommand { get; }

    private SecretElementCore Secret => ElementCore;

    private ISecretProtector Protector => _protector ??= GetAppService<ISecretProtector>() ?? new DpapiSecretProtector();

    private ISecretClipboard Clipboard => _clipboard ??= GetAppService<ISecretClipboard>() ?? new WpfSecretClipboard();

    /// <summary>The label shown above the value ("Password", "API key").</summary>
    public string Label
    {
        get => _label;
        set => SetProperty(ref _label, value ?? string.Empty);
    }

    public bool HasValue => Secret.HasValue;

    /// <summary>What a masked view shows: a fixed-length mask (never the real length), or a hint when empty.</summary>
    public string MaskedValue => Secret.HasValue ? SecretElementCore.Mask : "No value yet";

    /// <summary>What a revealed view shows: the decrypted value, or why it cannot be decrypted.</summary>
    public string RevealedText => _revealError ?? Secret.RevealedValue ?? string.Empty;

    /// <summary>True while at least one view (card or popup) has its eye toggle on.</summary>
    public bool IsRevealed => _revealers > 0 && Secret.IsRevealed;

    public bool HasRevealError => _revealError is not null;

    public bool IsEditingValue
    {
        get => _isEditingValue;
        set => SetProperty(ref _isEditingValue, value);
    }

    public string? StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(_statusText);

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
    }

    public int ClipboardClearSeconds => Secret.Data.ClipboardClearSeconds;

    public string CopyToolTip => Secret.ClipboardClearDelay is { } delay
        ? $"Copy the value (kept out of clipboard history, cleared after {delay.TotalSeconds:0} s)"
        : "Copy the value (kept out of clipboard history)";

    /// <summary>Secrets are never matched by Quick Open.</summary>
    public override string SearchText => string.Empty;

    /// <summary>Secrets are never given to AI features.</summary>
    public override string? AiContextText => null;

    /// <summary>Replaces the protector and clipboard (tests, hosts without DPAPI) and the delay used for clipboard clearing.</summary>
    public void UseServices(ISecretProtector protector, ISecretClipboard clipboard, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _delay = delay ?? Task.Delay;
    }

    public void BeginSetValue()
    {
        StatusText = null;
        IsEditingValue = true;
    }

    /// <summary>
    /// Ctrl+V while the card is selected: the text becomes the value, and never a readable card on the pad. A stored value
    /// is not replaced unasked: the value box opens for it.
    /// </summary>
    public async Task<bool> PasteAsync()
    {
        string? text = Clipboard.GetText()?.TrimEnd('\r', '\n');
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (HasValue)
        {
            BeginSetValue();
            StatusIsError = false;
            StatusText = "This card has a value. Paste again in the box to replace it.";
        }
        else
        {
            await SetValueAsync(text);
        }

        return true;
    }

    /// <summary>A view turned its eye toggle on: decrypts for display (first revealer only).</summary>
    public void AddRevealer()
    {
        _revealers++;
        if (_revealers == 1)
        {
            _revealError = Secret.TryReveal(Protector, out string? error) ? null : error;
        }

        NotifyRevealState();
    }

    /// <summary>A view turned its eye toggle off or closed: masks again when no view reveals the value.</summary>
    public void RemoveRevealer()
    {
        _revealers = Math.Max(0, _revealers - 1);
        if (_revealers == 0)
        {
            Secret.Hide();
            _revealError = null;
        }

        NotifyRevealState();
    }

    /// <summary>Encrypts <paramref name="value"/> and saves it (empty clears the value).</summary>
    public async Task SetValueAsync(string? value)
    {
        Secret.SetValue(value, Protector);
        IsEditingValue = false;
        StatusIsError = false;
        StatusText = string.IsNullOrEmpty(value) ? "Value cleared." : "Value saved (encrypted with your Windows account).";
        NotifyValueState();
        await CommitEditsAsync();
    }

    /// <summary>Loaded or changed from outside (undo, refresh): a new core, so every view starts masked again.</summary>
    protected override void OnCoreReloaded()
    {
        Label = Secret.Label;
        _revealers = 0;
        _revealError = null;
        NotifyValueState();
    }

    protected override void WriteElementData()
    {
        Secret.SetLabel(Label);
        base.WriteElementData();
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        new("secret.copy", "Copy Secret Value", CopyValueCommand);

    protected override string ContentName => "its label and saved value";

    protected override string? ClearNote => "The value is not shown anywhere.";

    protected override void StopWork()
    {
        base.StopWork();
        IsEditingValue = false;
        StatusText = null;
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add("secret.copy", "Copy Secret Value", CopyValueCommand, ActionGroups.Element, 0, Everywhere,
            toolTip: CopyToolTip);
        actions.Add("secret.setValue", HasValue ? "Change Secret Value…" : "Set Secret Value…", BeginSetValueCommand, ActionGroups.Element, 10, Everywhere);
        actions.Add(new ActionDescriptor("secret.clipboardClear", "Clear Clipboard After")
        {
            Group = ActionGroups.Element,
            Order = 20,
            Placement = ActionPlacement.ContextMenu,
            ToolTip = "How long a copied secret stays on the clipboard",
            Children =
            [
                Child("secret.clipboardClear.15", "15 seconds", SetClipboardClearCommand, "15", ClipboardClearSeconds == 15),
                Child("secret.clipboardClear.30", "30 seconds", SetClipboardClearCommand, "30", ClipboardClearSeconds == 30),
                Child("secret.clipboardClear.60", "1 minute", SetClipboardClearCommand, "60", ClipboardClearSeconds == 60),
                Child("secret.clipboardClear.0", "Never", SetClipboardClearCommand, "0", ClipboardClearSeconds == 0)
            ]
        });

        // Secrets never go to AI: drop the common AI actions.
        actions.Remove("ai.autoClassify");
        actions.Remove("ai.branch");
        actions.Remove("ai.batchEnrich");
    }

    protected override void OnDisposing()
    {
        _clipboardClear?.Cancel();
        _clipboardClear?.Dispose();
        _clipboardClear = null;
        Secret.Hide();
        base.OnDisposing();
    }

    private async Task SaveValueAsync(object? parameter)
    {
        string? value = parameter switch
        {
            PasswordBox box => box.Password,
            string text => text,
            _ => null
        };

        if (parameter is PasswordBox passwordBox)
        {
            passwordBox.Clear();
        }

        if (value is null)
        {
            IsEditingValue = false;
            return;
        }

        await SetValueAsync(value);
    }

    private void CopyValue()
    {
        if (!Secret.TryGetValue(Protector, out string value, out string? error))
        {
            StatusIsError = true;
            StatusText = error;
            return;
        }

        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        Clipboard.SetSensitiveText(value);
        _clipboardClear?.Cancel();
        _clipboardClear?.Dispose();
        _clipboardClear = null;
        StatusIsError = false;
        if (Secret.ClipboardClearDelay is not { } delay)
        {
            StatusText = "Copied (kept out of clipboard history).";
            return;
        }

        StatusText = $"Copied. The clipboard clears in {delay.TotalSeconds:0} s.";
        _clipboardClear = new CancellationTokenSource();
        _ = ClearClipboardLaterAsync(value, delay, _clipboardClear.Token);
    }

    private async Task ClearClipboardLaterAsync(string copied, TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await _delay(delay, ct);
            await DeliveryBus.RunOnUiAsync(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (SecretElementCore.ShouldClearClipboard(Clipboard.GetText(), copied))
                {
                    Clipboard.Clear();
                    StatusText = "Clipboard cleared.";
                }
                else
                {
                    StatusText = null;
                }
            }, ct);
        }
        catch (OperationCanceledException)
        {
            // A newer copy (or closing the card) replaced this clear.
        }
    }

    private async Task SetClipboardClearAsync(string? seconds)
    {
        if (!int.TryParse(seconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            return;
        }

        await ApplyAsync(core => core.SetClipboardClearSeconds(value), reload: false);
        OnPropertyChanged(nameof(ClipboardClearSeconds));
        OnPropertyChanged(nameof(CopyToolTip));
    }

    private void NotifyValueState()
    {
        OnPropertyChanged(nameof(HasValue));
        OnPropertyChanged(nameof(MaskedValue));
        OnPropertyChanged(nameof(ClipboardClearSeconds));
        OnPropertyChanged(nameof(CopyToolTip));
        NotifyRevealState();
        (CopyValueCommand as RelayCommand)?.NotifyCanExecuteChanged();
    }

    private void NotifyRevealState()
    {
        OnPropertyChanged(nameof(IsRevealed));
        OnPropertyChanged(nameof(RevealedText));
        OnPropertyChanged(nameof(HasRevealError));
    }
}

/// <summary>Clipboard access for secrets: copy outside clipboard history/cloud sync, read back, clear.</summary>
public interface ISecretClipboard
{
    void SetSensitiveText(string text);

    string? GetText();

    void Clear();
}

/// <summary>
/// WPF clipboard for secrets. The value is tagged with the Windows formats that keep it out of clipboard history
/// (Win+V) and cloud clipboard sync.
/// </summary>
public sealed class WpfSecretClipboard : ISecretClipboard
{
    public void SetSensitiveText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        DataObject data = new();
        data.SetText(text, TextDataFormat.UnicodeText);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        Retry(() => System.Windows.Clipboard.SetDataObject(data, copy: true));
    }

    public string? GetText()
    {
        string? text = null;
        Retry(() => text = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null);
        return text;
    }

    public void Clear() => Retry(System.Windows.Clipboard.Clear);

    private static void Retry(Action action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (COMException) when (attempt < 4)
            {
                Thread.Sleep(25);
            }
        }
    }
}

/// <summary>
/// Attached behaviours of the Secret body (no code-behind in templates):
/// <c>RevealToggle</c> (a ToggleButton reveals the value in its own view and masks it again when unchecked or unloaded),
/// <c>SubmitCommand</c>/<c>CancelCommand</c> (Enter/Escape in the value PasswordBox) and <c>ExportMask</c> (the value
/// area exports as a mask in PNG export even while revealed).
/// </summary>
public static class SecretBehaviors
{
    public static readonly DependencyProperty RevealToggleProperty = DependencyProperty.RegisterAttached(
        "RevealToggle", typeof(bool), typeof(SecretBehaviors), new PropertyMetadata(false, OnRevealToggleChanged));

    public static readonly DependencyProperty SubmitCommandProperty = DependencyProperty.RegisterAttached(
        "SubmitCommand", typeof(ICommand), typeof(SecretBehaviors), new PropertyMetadata(null, OnPasswordCommandChanged));

    public static readonly DependencyProperty CancelCommandProperty = DependencyProperty.RegisterAttached(
        "CancelCommand", typeof(ICommand), typeof(SecretBehaviors), new PropertyMetadata(null, OnPasswordCommandChanged));

    public static readonly DependencyProperty ExportMaskProperty = DependencyProperty.RegisterAttached(
        "ExportMask", typeof(bool), typeof(SecretBehaviors), new PropertyMetadata(false, OnExportMaskChanged));

    private static readonly DependencyProperty ExportRegistrationProperty = DependencyProperty.RegisterAttached(
        "ExportRegistration", typeof(IDisposable), typeof(SecretBehaviors), new PropertyMetadata(null));

    private static readonly DependencyProperty RevealOwnerProperty = DependencyProperty.RegisterAttached(
        "RevealOwner", typeof(SecretElementViewModel), typeof(SecretBehaviors), new PropertyMetadata(null));

    public static bool GetRevealToggle(DependencyObject d) => (bool)d.GetValue(RevealToggleProperty);

    public static void SetRevealToggle(DependencyObject d, bool value) => d.SetValue(RevealToggleProperty, value);

    public static ICommand? GetSubmitCommand(DependencyObject d) => (ICommand?)d.GetValue(SubmitCommandProperty);

    public static void SetSubmitCommand(DependencyObject d, ICommand? value) => d.SetValue(SubmitCommandProperty, value);

    public static ICommand? GetCancelCommand(DependencyObject d) => (ICommand?)d.GetValue(CancelCommandProperty);

    public static void SetCancelCommand(DependencyObject d, ICommand? value) => d.SetValue(CancelCommandProperty, value);

    public static bool GetExportMask(DependencyObject d) => (bool)d.GetValue(ExportMaskProperty);

    public static void SetExportMask(DependencyObject d, bool value) => d.SetValue(ExportMaskProperty, value);

    private static void OnRevealToggleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleButton toggle)
        {
            return;
        }

        toggle.Checked -= OnRevealChecked;
        toggle.Unchecked -= OnRevealUnchecked;
        toggle.Unloaded -= OnRevealUnloaded;
        if (e.NewValue is true)
        {
            toggle.Checked += OnRevealChecked;
            toggle.Unchecked += OnRevealUnchecked;
            toggle.Unloaded += OnRevealUnloaded;
        }
    }

    private static void OnRevealChecked(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { DataContext: SecretElementViewModel vm } toggle && toggle.GetValue(RevealOwnerProperty) is null)
        {
            toggle.SetValue(RevealOwnerProperty, vm);
            vm.AddRevealer();
        }
    }

    private static void OnRevealUnchecked(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle && toggle.GetValue(RevealOwnerProperty) is SecretElementViewModel vm)
        {
            toggle.ClearValue(RevealOwnerProperty);
            vm.RemoveRevealer();
        }
    }

    private static void OnRevealUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle && toggle.IsChecked == true)
        {
            toggle.IsChecked = false;
        }
    }

    private static void OnPasswordCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        box.PreviewKeyDown -= OnPasswordKeyDown;
        if (GetSubmitCommand(box) is not null || GetCancelCommand(box) is not null)
        {
            box.PreviewKeyDown += OnPasswordKeyDown;
        }
    }

    private static void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not PasswordBox box)
        {
            return;
        }

        if (e.Key == Key.Enter && GetSubmitCommand(box) is { } submit)
        {
            e.Handled = true;
            if (submit.CanExecute(box))
            {
                submit.Execute(box);
            }
        }
        else if (e.Key == Key.Escape && GetCancelCommand(box) is { } cancel)
        {
            e.Handled = true;
            box.Clear();
            if (cancel.CanExecute(null))
            {
                cancel.Execute(null);
            }
        }
    }

    private static void OnExportMaskChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.Loaded -= OnMaskHostLoaded;
        element.Unloaded -= OnMaskHostUnloaded;
        if (e.NewValue is true)
        {
            element.Loaded += OnMaskHostLoaded;
            element.Unloaded += OnMaskHostUnloaded;
            if (element.IsLoaded)
            {
                Register(element);
            }
        }
        else
        {
            Unregister(element);
        }
    }

    private static void OnMaskHostLoaded(object sender, RoutedEventArgs e) => Register((FrameworkElement)sender);

    private static void OnMaskHostUnloaded(object sender, RoutedEventArgs e) => Unregister((FrameworkElement)sender);

    private static void Register(FrameworkElement host)
    {
        Unregister(host);
        host.SetValue(ExportRegistrationProperty, CardSnapshotRegistry.Register(host, _ => Task.FromResult(RenderMask(host))));
    }

    private static void Unregister(FrameworkElement host)
    {
        if (host.GetValue(ExportRegistrationProperty) is IDisposable registration)
        {
            registration.Dispose();
            host.ClearValue(ExportRegistrationProperty);
        }
    }

    /// <summary>The value area as it looks masked (only needed while a view has the value revealed).</summary>
    private static ImageSource? RenderMask(FrameworkElement host)
    {
        if (host.DataContext is not SecretElementViewModel { IsRevealed: true } || host.ActualWidth < 1 || host.ActualHeight < 1)
        {
            return null;
        }

        Brush background = FindOpaqueBackground(host);
        Brush ink = System.Windows.Documents.TextElement.GetForeground(host) ?? Brushes.Gray;
        double dpiScale = 2;
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background, null, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            FormattedText mask = new(
                SecretElementCore.Mask,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                14,
                ink,
                dpiScale);
            dc.DrawText(mask, new Point(10, Math.Max(0, (host.ActualHeight - mask.Height) / 2)));
        }

        RenderTargetBitmap bitmap = new(
            (int)Math.Ceiling(host.ActualWidth * dpiScale),
            (int)Math.Ceiling(host.ActualHeight * dpiScale),
            96 * dpiScale,
            96 * dpiScale,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Brush FindOpaqueBackground(DependencyObject start)
    {
        for (DependencyObject? current = start; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            Brush? brush = current switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                Control control => control.Background,
                _ => null
            };

            if (brush is SolidColorBrush { Color.A: 255 } solid)
            {
                return solid;
            }
        }

        return System.Windows.Application.Current?.TryFindResource("SurfaceBrush") as Brush ?? Brushes.White;
    }
}
