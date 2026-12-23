using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Checker;
using Maswadda.App.Elements;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Maswadda.Application.Models;

namespace Maswadda.App.StagedWriting;

/// <summary>What to open the staged writer with: agent J's task packet (target folder included), the Checker's findings and the tier.</summary>
public sealed record StagedWriterRequest(CodeTaskPacket Packet, CheckerResult? Findings = null, AiModelTier Tier = AiModelTier.Tiny);

/// <summary>
/// Routed command that opens the staged writer. Parameter: a <see cref="StagedWriterRequest"/> or a card view model (a
/// text, code or list card becomes the task through J's packet builder; a FolderShortcut card becomes the target folder).
/// The card entry is the "stagedWriter.writeCode" action descriptor added by <see cref="StagedWriterHost"/> (an
/// <see cref="ICardActionProvider"/>); the Checker panel's "Write code for this task…" button opens the same writer.
/// </summary>
public static class StagedWriterCommands
{
    public static readonly RoutedUICommand Open = new("Write Code for This Task…", nameof(Open), typeof(StagedWriterCommands));
}

/// <summary>Lets code without a window (the Checker panel) ask the main window's host to open the writer.</summary>
public sealed class StagedWriterOpener
{
    public Func<StagedWriterRequest, bool>? Handler { get; set; }

    public bool TryOpen(StagedWriterRequest request) => Handler?.Invoke(request) ?? false;
}

/// <summary>Builds hosts for a window (holds the singletons the staged writer needs).</summary>
public sealed class StagedWriterHostFactory(
    StagedWriterExecutor executor,
    ClaudeCodeReviewLauncher launcher,
    TerminalSessionService terminals,
    INotificationCenter notifications,
    IClipboardPort clipboard,
    IShellLauncherPort shell,
    IUiDeliveryBus deliveryBus,
    CodeTaskPacketBuilder packetBuilder,
    StagedWriterOpener opener,
    ICodeCheckModelPort? model = null)
{
    public StagedWriterHost Attach(Window mainWindow, BoardViewModel board, Action<TerminalSession> revealTerminal) =>
        new(mainWindow, board, revealTerminal, this);

    internal StagedChangesWindow CreateWindow(BoardViewModel board, Action<TerminalSession> revealTerminal)
    {
        var dialog = new DialogViewModel(deliveryBus);
        var services = new StagedWriterServices(executor, model, launcher, terminals, dialog, notifications, clipboard, shell, new BoardStagedWriterBridge(board));
        var viewModel = new StagedChangesViewModel(services);
        viewModel.TerminalTabOpened += (_, session) => revealTerminal(session);
        return new StagedChangesWindow(viewModel, dialog);
    }

    internal StagedWriterOpener Opener => opener;

    internal CodeTaskPacketBuilder PacketBuilder => packetBuilder;
}

/// <summary>
/// Hooks the staged writer into the main window: handles <see cref="StagedWriterCommands.Open"/> and the Checker's
/// request, opens one <see cref="StagedChangesWindow"/> per task, and closes them when the main window closes (L's startup
/// cleanup removes staging copies left behind). Keeps the window's own code-behind change to one line. It also adds the
/// "Write Code for This Task…" action to text, code, list and FolderShortcut cards (popover, context menu, palette).
/// </summary>
public sealed class StagedWriterHost : IDisposable
{

    private readonly Window _mainWindow;
    private readonly BoardViewModel _board;
    private readonly Action<TerminalSession> _revealTerminal;
    private readonly StagedWriterHostFactory _factory;
    private readonly CommandBinding _binding;
    private readonly List<StagedChangesWindow> _windows = [];
    private readonly StagedWriterCardActions _cardActions;

    internal StagedWriterHost(Window mainWindow, BoardViewModel board, Action<TerminalSession> revealTerminal, StagedWriterHostFactory factory)
    {
        _mainWindow = mainWindow;
        _board = board;
        _revealTerminal = revealTerminal;
        _factory = factory;
        _binding = new CommandBinding(StagedWriterCommands.Open, OnOpenExecuted);
        _mainWindow.CommandBindings.Add(_binding);
        _mainWindow.Closed += OnMainWindowClosed;
        _factory.Opener.Handler = Open;
        _cardActions = new StagedWriterCardActions(card => Open(FromCard(card)));
        _board.CardActionProviders.Add(_cardActions);
    }

    /// <summary>Opens the writer for a request (reusing a window whose task has not started yet).</summary>
    public bool Open(StagedWriterRequest request)
    {
        StagedChangesWindow? window = _windows.FirstOrDefault(w => w.ViewModel.Execution is null);
        if (window is null)
        {
            window = _factory.CreateWindow(_board, _revealTerminal);
            window.Closed += (_, _) => _windows.Remove(window);
            _windows.Add(window);
            window.Show();
        }

        window.ViewModel.LoadRequest(request);
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
        return true;
    }

    private void OnOpenExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        StagedWriterRequest request = e.Parameter switch
        {
            StagedWriterRequest r => r,
            CanvasItemViewModel card => FromCard(card),
            _ => new StagedWriterRequest(PacketFor([], null))
        };
        Open(request);
        e.Handled = true;
    }

    /// <summary>
    /// A request from a card, built with agent J's packet builder (Secret cards are never read): a text, code or list card
    /// is the task; a FolderShortcut card is the target folder. The pad's Folder cards are the linked folders.
    /// </summary>
    public StagedWriterRequest FromCard(CanvasItemViewModel card)
    {
        if (card.IsFolderShortcutCard)
        {
            return new StagedWriterRequest(PacketFor([], card.ResolvedFilePath ?? card.TextContent));
        }

        CodeTaskSource? source = card.ItemType == CanvasItemType.Secret ? null : CheckerCardSources.ToSource(card);
        return new StagedWriterRequest(PacketFor(source is null ? [] : [source], null, card.Id));
    }

    private CodeTaskPacket PacketFor(IReadOnlyList<CodeTaskSource> sources, string? target, Guid? cardId = null)
    {
        IReadOnlyList<string> folders = CheckerCardSources.FolderShortcutPaths(_board.Items);
        string? chosen = target ?? (folders.Count == 1 ? folders[0] : null);
        var buildRequest = new CodeTaskBuildRequest(
            sources,
            chosen is null || folders.Contains(chosen, StringComparer.OrdinalIgnoreCase) ? folders : [.. folders, chosen],
            cardId is null ? CodeTaskOrigin.PastedText : CodeTaskOrigin.SelectedCards,
            _board.ActiveBoard?.Title,
            chosen);
        return CodeTaskGoalDrafter.DraftWithRules(_factory.PacketBuilder.Build(buildRequest));
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        foreach (StagedChangesWindow window in _windows.ToList())
        {
            window.CloseWithoutPrompt();
        }

        Dispose();
    }

    public void Dispose()
    {
        _board.CardActionProviders.Remove(_cardActions);
        _mainWindow.CommandBindings.Remove(_binding);
        _mainWindow.Closed -= OnMainWindowClosed;
        if (_factory.Opener.Handler == Open)
        {
            _factory.Opener.Handler = null;
        }
    }
}

/// <summary>
/// "Write Code for This Task…" on text, code, list and FolderShortcut cards (context menu and command palette: a rare,
/// structural action under B1's popover / context-menu split): the
/// card becomes the task, or the folder becomes the target. Registered by <see cref="StagedWriterHost"/>.
/// </summary>
public sealed class StagedWriterCardActions(Action<CanvasItemViewModel> open) : ICardActionProvider
{
    public const string WriteCodeActionId = "stagedWriter.writeCode";

    /// <summary>Cards that can start the staged writer: a task (text, code, list) or a target folder (FolderShortcut).</summary>
    public static bool CanStartFrom(CanvasItemViewModel card) => card.IsAnyTextOrCodeCard || card.IsFolderShortcutCard;

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        if (!CanStartFrom(element))
        {
            return;
        }

        actions.Add(
            WriteCodeActionId,
            "Write Code for This Task…",
            new RelayCommand(() => open(element)),
            ActionGroups.Element,
            92,
            ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Plan and write a code change in an isolated staging copy, review it with Claude Code, then apply or discard. Uses this card as the task, or this folder as the target.");
    }
}

/// <summary>The current pad as seen by the staged writer.</summary>
public sealed class BoardStagedWriterBridge(BoardViewModel board) : IStagedWriterBoardBridge
{
    public IReadOnlyList<FolderChoice> GetFolderShortcuts() =>
        board.Items
            .Where(i => i.IsFolderShortcutCard)
            .Select(i => new FolderChoice(i.Title, i.ResolvedFilePath ?? i.TextContent ?? string.Empty))
            .Where(c => c.Path.Length > 0)
            .DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public async Task<bool> AddRecordCardAsync(string title, string markdown)
    {
        if (board.ActiveBoard is null)
        {
            return false;
        }

        Point center = board.GetViewportCenterWorld();
        CanvasItemViewModel? card = await board.CreateElementAtAsync(
            CanvasItemType.Code,
            center.X,
            center.Y,
            title: title,
            textContent: markdown,
            codeLanguage: "markdown",
            enterEditMode: false);
        return card is not null;
    }
}

public static class StagedWriterServiceCollectionExtensions
{
    /// <summary>
    /// Registers the staged writer as agent J's first real <see cref="ICodeTaskExecutor"/> ("Write code for this task…"),
    /// the Claude Code launcher and the window factory. Its staging copies come from L's IIsolatedWorkspaceFactory and its
    /// build/test steps from IValidationRunner (AddMaswaddaValidation); models from J's ICodeCheckModelPort.
    /// </summary>
    public static IServiceCollection AddMaswaddaStagedWriter(this IServiceCollection services)
    {
        services.AddSingleton(sp => new StagedWriterExecutor(
            sp.GetRequiredService<IIsolatedWorkspaceFactory>(),
            sp.GetService<ICodeCheckModelPort>(),
            sp.GetService<IValidationRunner>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICodeTaskExecutor, StagedWriterExecutor>(sp => sp.GetRequiredService<StagedWriterExecutor>()));
        services.AddSingleton(sp => new ClaudeCodeReviewLauncher(sp.GetRequiredService<TerminalSessionService>()));
        services.AddSingleton<StagedWriterOpener>();
        services.AddSingleton<StagedWriterHostFactory>();
        return services;
    }
}
