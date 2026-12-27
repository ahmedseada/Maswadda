using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Checker;
using Maswadda.App.Elements;
using Maswadda.App.ProjectFolders;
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

/// <summary>
/// What to open a staged executor with: agent J's task packet (target folder included), the Checker's findings, the tier
/// (null: the executor's default) and the executor (null: agent P's code writer; "test-writer": agent Q's test writer).
/// </summary>
public sealed record StagedWriterRequest(CodeTaskPacket Packet, CheckerResult? Findings = null, AiModelTier? Tier = null, string? ExecutorId = null)
{
    public string EffectiveExecutorId => ExecutorId ?? StagedWriterExecutor.ExecutorId;
}

/// <summary>
/// Routed command that opens the staged writer. Parameter: a <see cref="StagedWriterRequest"/> or a card view model (a
/// text, code or list card becomes the task through J's packet builder; a FolderShortcut card becomes the target folder).
/// The card entry is the "stagedWriter.writeCode" action descriptor added by <see cref="StagedWriterHost"/> (an
/// <see cref="ICardActionProvider"/>); the Checker panel's "Write code for this task…" button opens the same writer.
/// </summary>
// The card entries are action descriptors from StagedWriterCardActions (one per staged executor); the Checker panel
// lists the same executors.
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
    IEnumerable<IStagedCodeTaskExecutor> executors,
    IEnumerable<IStagedExecutorPanelFactory> panels,
    ClaudeCodeReviewLauncher launcher,
    TerminalSessionService terminals,
    INotificationCenter notifications,
    IClipboardPort clipboard,
    IShellLauncherPort shell,
    IUiDeliveryBus deliveryBus,
    CodeTaskPacketBuilder packetBuilder,
    StagedWriterOpener opener,
    ICodeCheckModelPort? model = null,
    IIsolatedWorkspaceFactory? workspaces = null)
{
    public StagedWriterHost Attach(Window mainWindow, BoardViewModel board, Action<TerminalSession> revealTerminal) =>
        new(mainWindow, board, revealTerminal, this);

    private readonly IReadOnlyList<IStagedCodeTaskExecutor> _executors = executors.ToList();
    private readonly IReadOnlyList<IStagedExecutorPanelFactory> _panels = panels.ToList();

    /// <summary>The staged executors (code writer, test writer), in registration order.</summary>
    public IReadOnlyList<IStagedCodeTaskExecutor> Executors => _executors;

    internal StagedChangesWindow CreateWindow(BoardViewModel board, Action<TerminalSession> revealTerminal, string executorId)
    {
        IStagedCodeTaskExecutor executor = _executors.FirstOrDefault(e => string.Equals(e.Id, executorId, StringComparison.OrdinalIgnoreCase))
            ?? _executors.First(e => e.Id == StagedWriterExecutor.ExecutorId);
        var dialog = new DialogViewModel(deliveryBus);
        IStagedExecutorPanelFactory? panel = _panels.FirstOrDefault(p => string.Equals(p.ExecutorId, executor.Id, StringComparison.OrdinalIgnoreCase));
        var services = new StagedWriterServices(executor, model, launcher, terminals, dialog, notifications, clipboard, shell, new BoardStagedWriterBridge(board), panel, workspaces);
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
        _cardActions = new StagedWriterCardActions(
            factory.Executors.Select(StagedWriterCardActions.EntryFor).ToList(),
            (card, executorId) => Open(FromCard(card, executorId)));
        _board.CardActionProviders.Add(_cardActions);
    }

    /// <summary>Opens the writer for a request (reusing a window whose task has not started yet).</summary>
    public bool Open(StagedWriterRequest request)
    {
        string executorId = request.EffectiveExecutorId;
        StagedChangesWindow? window = _windows.FirstOrDefault(w => w.ViewModel.Execution is null && string.Equals(w.ViewModel.ExecutorId, executorId, StringComparison.OrdinalIgnoreCase));
        if (window is null)
        {
            window = _factory.CreateWindow(_board, _revealTerminal, executorId);
            window.Owner = _mainWindow; // opens centred on Maswadda (CenterOwner) and minimises with it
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
    public StagedWriterRequest FromCard(CanvasItemViewModel card, string? executorId = null)
    {
        if (card.IsFolderShortcutCard)
        {
            return new StagedWriterRequest(PacketFor([], card.ResolvedFilePath ?? card.TextContent), ExecutorId: executorId);
        }

        CodeTaskSource? source = card.ItemType == CanvasItemType.Secret ? null : CheckerCardSources.ToSource(card);
        CodeTaskPacket packet = PacketFor(source is null ? [] : [source], null, card);
        return new StagedWriterRequest(executorId == Maswadda.Application.TestWriting.TestWriterExecutor.ExecutorId ? WithTestGoal(packet) : packet, ExecutorId: executorId);
    }

    /// <summary>A card with only code: the goal is what the user chose in the menu, to test this code.</summary>
    public static CodeTaskPacket WithTestGoal(CodeTaskPacket packet) =>
        packet.GoalSource == PacketFieldSource.Missing && packet.AcceptanceCriteria.Count == 0
            && packet.Errors.Count == 0 && string.IsNullOrWhiteSpace(packet.Notes) && packet.Snippets.Count > 0
            ? packet with { Goal = $"Test what this {SnippetDraftFolder.DisplayName(packet.Snippets[0].Language)} code does." }
            : packet;

    /// <summary>
    /// The folders a task can use, and the one to start with: the card's own, the pad's, else the pad's only Folder card.
    /// None: the draft folder, which can also be chosen in the window.
    /// </summary>
    public static (IReadOnlyList<string> Folders, string? Default) FoldersFor(BoardViewModel board, CanvasItemViewModel? card)
    {
        CanvasItemViewModel[] cards = card is null ? [] : [card];
        IReadOnlyList<string> folders = ProjectFolderOrder.For(board, cards, CheckerCardSources.FolderShortcutPaths(board.Items));
        return (folders, ProjectFolderOrder.For(board, cards).FirstOrDefault() ?? (folders.Count == 1 ? folders[0] : null));
    }

    private CodeTaskPacket PacketFor(IReadOnlyList<CodeTaskSource> sources, string? target, CanvasItemViewModel? card = null)
    {
        (IReadOnlyList<string> folders, string? byOrder) = FoldersFor(_board, card);
        string? chosen = target ?? byOrder;
        var buildRequest = new CodeTaskBuildRequest(
            sources,
            chosen is null || folders.Contains(chosen, StringComparer.OrdinalIgnoreCase) ? folders : [.. folders, chosen],
            card is null ? CodeTaskOrigin.PastedText : CodeTaskOrigin.SelectedCards,
            _board.ActiveBoard?.Title,
            chosen);
        return _factory.PacketBuilder.Build(buildRequest);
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
/// Card actions of the staged executors on task cards (text, code, lists) and Folder cards, in the context menu and the
/// command palette (a rare, structural action under B1's popover / context-menu split): "Write Code for This Task…"
/// (agent P) and "Write &amp; Run Tests for This Task…" (agent Q). The card becomes the task, or the folder becomes the
/// target. Opening only shows the window; every step there is the user's. Registered by <see cref="StagedWriterHost"/>.
/// </summary>
public sealed class StagedWriterCardActions : ICardActionProvider
{
    public const string WriteCodeActionId = "stagedWriter.writeCode";
    public const string WriteTestsActionId = "stagedWriter.writeTests";

    private readonly IReadOnlyList<Entry> _entries;
    private readonly Action<CanvasItemViewModel, string> _open;

    /// <summary>One entry per executor (code writer, test writer).</summary>
    public StagedWriterCardActions(IReadOnlyList<Entry> entries, Action<CanvasItemViewModel, string> open)
    {
        _entries = entries ?? throw new ArgumentNullException(nameof(entries));
        _open = open ?? throw new ArgumentNullException(nameof(open));
    }

    /// <summary>Only the code writer's entry.</summary>
    public StagedWriterCardActions(Action<CanvasItemViewModel> open)
        : this([CodeWriterEntry], (card, _) => open(card))
    {
    }

    /// <summary>One action of one executor.</summary>
    public sealed record Entry(string ActionId, string ExecutorId, string Label, string ToolTip);

    private static Entry CodeWriterEntry { get; } = new(WriteCodeActionId, StagedWriterExecutor.ExecutorId, "Write Code for This Task…",
        "Plan and write a code change in an isolated staging copy, review it with Claude Code, then apply or discard. Uses this card as the task, or this folder as the target.");

    /// <summary>The card action for a registered staged executor.</summary>
    public static Entry EntryFor(IStagedCodeTaskExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);
        return executor.Id switch
        {
            StagedWriterExecutor.ExecutorId => CodeWriterEntry,
            Maswadda.Application.TestWriting.TestWriterExecutor.ExecutorId => new(WriteTestsActionId, executor.Id, "Write & Run Tests for This Task…",
                "Plan tests per acceptance criterion, write them in an isolated staging copy, run them in the sandbox when you click Run, and get a verdict per criterion. Only test files are written. Uses this card as the task, or this folder as the target."),
            _ => new("stagedWriter." + executor.Id, executor.Id, executor.DisplayName, executor.Description)
        };
    }

    /// <summary>Cards that can start a staged executor: a task (text, code, list) or a target folder (FolderShortcut); never a Secret.</summary>
    public static bool CanStartFrom(CanvasItemViewModel card) =>
        (card.IsAnyTextOrCodeCard || card.IsFolderShortcutCard) && card.ItemType != CanvasItemType.Secret;

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        if (!CanStartFrom(element))
        {
            return;
        }

        int order = 92;
        foreach (Entry entry in _entries)
        {
            Entry current = entry;
            actions.Add(
                current.ActionId,
                current.Label,
                new RelayCommand(() => _open(element, current.ExecutorId)),
                ActionGroups.Code,
                order++,
                ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
                toolTip: current.ToolTip);
        }
    }
}

/// <summary>The current pad as seen by the staged writer.</summary>
public sealed class BoardStagedWriterBridge(BoardViewModel board) : IStagedWriterBoardBridge
{
    public IReadOnlyList<FolderChoice> GetFolderShortcuts() =>
        board.Items
            .Where(i => i.IsFolderShortcutCard)
            .Select(i => new FolderChoice(i.Title, Path.TrimEndingDirectorySeparator(ProjectFolderOrder.PathOf(i) ?? string.Empty)))
            .Prepend(new FolderChoice("This pad's folder", ProjectFolderOrder.PadFolder(board) ?? string.Empty))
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

    public Task<ResultCardOutcome> AddCodeCardAsync(Guid? sourceCardId, string title, string code, string language, string linkLabel, int index) =>
        board.RunAsOneStepAsync($"Add “{title}”", () => AddLinkedCodeCardAsync(sourceCardId, title, code, language, linkLabel, index));

    private async Task<ResultCardOutcome> AddLinkedCodeCardAsync(Guid? sourceCardId, string title, string code, string language, string linkLabel, int index)
    {
        if (board.ActiveBoard is null)
        {
            return ResultCardOutcome.NotAdded;
        }

        CanvasItemViewModel? source = sourceCardId is { } id ? board.Items.FirstOrDefault(i => i.Id == id) : null;
        Point at = source is null
            ? board.GetViewportCenterWorld() + new Vector(index * 40, index * 260)
            : board.FreeSpotBeside(source, CanvasItemType.Code, gap: 60);
        CanvasItemViewModel? card = await board.CreateElementAtAsync(
            CanvasItemType.Code,
            at.X,
            at.Y,
            title: title,
            textContent: code,
            codeLanguage: language,
            fontFamily: "Consolas",
            enterEditMode: false);
        if (card is null)
        {
            return ResultCardOutcome.NotAdded;
        }

        if (source is null)
        {
            return ResultCardOutcome.Added;
        }

        await board.ConnectCardsAsync(source, card, linkLabel, ConnectionStyle.Dashed);
        return ResultCardOutcome.AddedAndLinked;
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
            sp.GetService<IValidationRunner>(),
            repoFiles: sp.GetService<IRepoFileList>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICodeTaskExecutor, StagedWriterExecutor>(sp => sp.GetRequiredService<StagedWriterExecutor>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStagedCodeTaskExecutor, StagedWriterExecutor>(sp => sp.GetRequiredService<StagedWriterExecutor>()));
        services.AddSingleton(sp => new ClaudeCodeReviewLauncher(sp.GetRequiredService<TerminalSessionService>()));
        services.AddSingleton<StagedWriterOpener>();
        services.AddSingleton<TerminalAgentWorkers>();
        services.AddSingleton<TerminalAgentEnds>();
        services.AddSingleton<Elements.AgenticCodeRuns>();
        services.AddSingleton<StagedWriterHostFactory>();
        return services;
    }
}
