using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Automation;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>What the small hook in a card's header says.</summary>
public enum HookSign
{
    None = 0,
    Off,
    On,
    Asks
}

/// <summary>The "When…" hooks of a card (<see cref="CardHook"/>).</summary>
public abstract partial class CanvasItemViewModel
{
    private IReadOnlyList<CardHook> _hooks = [];
    private HookSign _hookSign;
    private bool _followsHooks;
    private int _signIsQueued;

    public IReadOnlyList<CardHook> Hooks => _hooks;

    public HookSign HookSign
    {
        get => _hookSign;
        private set
        {
            if (SetProperty(ref _hookSign, value))
            {
                OnPropertyChanged(nameof(HasHookSign));
            }
        }
    }

    public bool HasHookSign => HookSign != HookSign.None;

    public string HookSignToolTip => string.Join('\n', _hooks.Select(h => $"{SentenceOf(h)}{(StateOf(h) is not { IsOn: true } state ? " (off)" : state.Question is null ? string.Empty : " (asks you first)")}"));

    /// <summary>What a click on the sign opens; built then.</summary>
    public IEnumerable<ActionDescriptor> HookMenu
    {
        get
        {
            foreach (ActionDescriptor entry in GetAppService<CardHooksHost>()?.MenuOf(this) ?? [])
            {
                yield return entry;
            }
        }
    }

    /// <summary>The hook in words, with the titles of the cards it names.</summary>
    internal string SentenceOf(CardHook hook) => hook.Sentence(ItemType, TitleOnPad);

    /// <summary>The title of a card of this pad; null when it is not there.</summary>
    internal string? TitleOnPad(Guid card) => (Host as BoardViewModel)?.Items.FirstOrDefault(i => i.Id == card)?.Title;

    /// <summary>The user's own GitLab server, for an address on it.</summary>
    internal string? OwnGitLabServer => GetAppService<ISettingsService>() is { } settings ? GitLabServers.OwnServerOf(settings.Current) : null;

    internal AutomationEngine? HookEngine => GetAppService<AutomationEngine>();

    /// <summary>A guest can neither define nor start a hook on the owner's computer.</summary>
    internal bool CanHaveHooks => HookEngine is not null && (Host as BoardViewModel)?.IsGuestPad != true;

    internal AutomationState? StateOf(CardHook hook) => CanHaveHooks ? HookEngine!.StateOf(Model, hook) : null;

    /// <summary>Stores what the user chose. A hook that is on stays on; a new one is off until its switch is used.</summary>
    public async Task SaveHookAsync(CardHook hook)
    {
        if (!CanHaveHooks)
        {
            return;
        }

        string? before = _hooks.FirstOrDefault(h => h.Id == hook.Id)?.Stored;
        if (before == hook.Stored)
        {
            return;
        }

        HookEngine!.ExpectEdit(hook.KeyOn(Id), BoardId, before, hook.Stored);
        await UpdateMetadataAsync(hook.In);
        HookEngine.Edited(Model, hook);
        RefreshHookSign();
    }

    public async Task RemoveHookAsync(CardHook hook)
    {
        if (CanHaveHooks)
        {
            HookEngine!.SwitchOff(hook.KeyOn(Id));
            await UpdateMetadataAsync(hook.NotIn);
        }
    }

    public async Task SwitchHookAsync(CardHook hook, bool on)
    {
        if (!CanHaveHooks)
        {
            return;
        }

        if (on)
        {
            await SaveHookAsync(hook);
            await HookEngine!.SwitchOnAsync(Model, hook);
        }
        else
        {
            HookEngine!.SwitchOff(hook.KeyOn(Id));
        }

        RefreshHookSign();
    }

    private void ReadHooks()
    {
        IReadOnlyList<CardHook> hooks = CardHook.Of(_metadata);
        if (hooks.Count == 0 && _hooks.Count == 0)
        {
            return; // nearly every card
        }

        _hooks = hooks;
        OnPropertyChanged(nameof(Hooks));
        if (!_followsHooks && hooks.Count > 0 && HookEngine is { } engine && !IsDisposed)
        {
            _followsHooks = true;
            engine.Changed += OnHookChanged;
        }

        RefreshHookSign();
    }

    private void RefreshHookSign()
    {
        List<AutomationState?> states = [.. _hooks.Select(StateOf)];
        HookSign = states.Count == 0 ? HookSign.None
            : states.Any(s => s is { IsOn: true, Question: not null }) ? HookSign.Asks
            : states.Any(s => s is { IsOn: true }) ? HookSign.On
            : HookSign.Off;
        OnPropertyChanged(nameof(HookSignToolTip));
    }

    /// <summary>Raised by the engine on its own thread; many in a row are one refresh, after typing and clicking.</summary>
    private void OnHookChanged(Guid key)
    {
        if (!_hooks.Any(h => h.KeyOn(Id) == key) || Interlocked.Exchange(ref _signIsQueued, 1) != 0)
        {
            return;
        }

        _ = OnWindowAsync(() =>
        {
            Interlocked.Exchange(ref _signIsQueued, 0);
            if (!IsDisposed)
            {
                RefreshHookSign();
            }
        });
    }

    /// <summary>Runs on the thread of the window, after typing and clicking.</summary>
    internal Task OnWindowAsync(Action run) => DeliveryBus.RunOnUiAsync(() =>
    {
        if (Dispatcher.FromThread(Thread.CurrentThread) is { } window)
        {
            _ = window.InvokeAsync(run, DispatcherPriority.Background);
        }
        else
        {
            run();
        }
    });

    internal bool IsClosed => IsDisposed;

    internal void SayOfHook(string text) =>
        Notifications.Publish(ItemType == CanvasItemType.Event ? Definition.DisplayName : "When…", text, ToastSeverity.Info, NotificationCategory.Feature);

    internal void ReportHookProblem(Exception ex) => Notifications.ReportCrash("When…", ex);

    private void LeaveHooks()
    {
        if (_followsHooks && HookEngine is { } engine)
        {
            engine.Changed -= OnHookChanged;
        }
    }
}
