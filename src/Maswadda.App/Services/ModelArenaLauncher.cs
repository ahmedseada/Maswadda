using System.Windows;
using System.Windows.Input;
using Maswadda.App.Controls;
using Maswadda.App.ViewModels;
using Maswadda.Application.Arena;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Services;

/// <summary>An entry point that opens the model arena: one descriptor per place it appears.</summary>
/// <param name="Id">Stable action id.</param>
/// <param name="Label">Button or command text.</param>
/// <param name="Tooltip">What it does.</param>
/// <param name="Group">Command group.</param>
/// <param name="Placement">Where it appears.</param>
/// <param name="Task">The task the arena opens on (null: the last one).</param>
public sealed record ArenaEntryPoint(string Id, string Label, string Tooltip, string Group, string Placement, ArenaTaskKind? Task = null);

/// <summary>
/// The model arena's entry points (L4.10): AI workbench "Arena", Settings → AI &amp; Models "Compare models", and Quick Open
/// commands (one general, one per task). Each surface reads its label and tooltip from here.
/// </summary>
/// <remarks>
/// The palette / Quick Open commands are action descriptors (<see cref="ToDescriptors"/>, listed by the main view model's
/// BuildCommandActions); the workbench card and the Settings row read their label and tooltip from here. "AI on" is not
/// required: the arena explains when AI is off.
/// </remarks>
public static class ModelArenaActions
{
    public static readonly ArenaEntryPoint Workbench = new(
        "ai.arena.open",
        "Arena: compare models",
        "Run two or more local models on your own cards with identical settings; compare outputs side by side, vote blind, see scores and the leaderboard.",
        "AI",
        "AI workbench");

    public static readonly ArenaEntryPoint SettingsCompare = new(
        "settings.ai.compare-models",
        "Compare models…",
        "Open the model arena to compare your installed models (or quantizations) on your own board content, then use the winner.",
        "AI & Models",
        "Settings → AI & Models");

    public static readonly ArenaEntryPoint QuickOpen = new(
        "command.arena.open",
        "Model Arena: Compare Local Models",
        "Side-by-side outputs, blind A/B vote, automatic scores and a leaderboard",
        "AI",
        "Quick Open");

    /// <summary>One Quick Open command per task ("Model Arena: Transcription (WER, CER)" …).</summary>
    public static IReadOnlyList<ArenaEntryPoint> QuickOpenPerTask { get; } =
    [
        .. ArenaTaskCatalog.All.Select(t => new ArenaEntryPoint(
            $"command.arena.{t.Kind.ToString().ToLowerInvariant()}",
            $"Model Arena: {t.DisplayName}",
            t.CardHint,
            "AI",
            "Quick Open",
            t.Kind))
    ];

    public static IReadOnlyList<ArenaEntryPoint> All { get; } = [Workbench, SettingsCompare, QuickOpen, .. QuickOpenPerTask];

    /// <summary>The command palette / Quick Open commands (the general one, then one per task) as action descriptors.</summary>
    public static IReadOnlyList<Actions.ActionDescriptor> ToDescriptors(ModelArenaLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        return
        [
            .. ((IEnumerable<ArenaEntryPoint>)[QuickOpen, .. QuickOpenPerTask]).Select((entry, index) =>
                new Actions.ActionDescriptor(entry.Id, entry.Label, new ViewModels.RelayCommand(() => launcher.Open(entry.Task)))
                {
                    Group = Actions.ActionGroups.Ai,
                    Order = index,
                    ToolTip = entry.Tooltip,
                    IconKey = "IconActivity",
                    Scope = Actions.ActionScope.App,
                    Placement = Actions.ActionPlacement.CommandPalette | Actions.ActionPlacement.QuickOpen
                })
        ];
    }
}

/// <summary>Opens the model arena window (one at a time, brought to the front when already open).</summary>
public sealed class ModelArenaLauncher
{
    private readonly IServiceProvider _services;
    private ModelArenaWindow? _window;

    public ModelArenaLauncher(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        OpenCommand = new RelayCommand(p => Open(p as ArenaTaskKind?));
    }

    /// <summary>Opens the arena; the parameter may be an <see cref="ArenaTaskKind"/> to start on.</summary>
    public ICommand OpenCommand { get; }

    public void Open(ArenaTaskKind? task = null)
    {
        ModelArenaViewModel viewModel = _services.GetRequiredService<ModelArenaViewModel>();
        if (_window is null)
        {
            _window = new ModelArenaWindow { DataContext = viewModel };
            Window? owner = System.Windows.Application.Current?.MainWindow;
            if (owner is not null && owner.IsVisible)
            {
                _window.Owner = owner;
            }

            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        else
        {
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
        }

        _ = viewModel.OnOpenedAsync(task);
    }
}
