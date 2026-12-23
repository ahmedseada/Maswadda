using System.Windows;
using System.Windows.Input;
using Maswadda.Ai.Idrak;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.StagedWriting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.StagedWriting;

/// <summary>What to open the staged writer with.</summary>
public sealed record StagedWriterRequest(CodeTaskPacket Packet, string? TargetFolder);

/// <summary>
/// Routed command that opens the staged writer. Parameter: a <see cref="StagedWriterRequest"/>, a card view model
/// (task text from a text/code/list card, or the folder of a FolderShortcut card), or a folder path.
/// </summary>
// WAVE2-MERGE: B1/F — expose this as ONE ActionDescriptor ("Write code for this task…", Card scope, Popover + ContextMenu +
// CommandPalette + QuickOpen) through F's ContributeActions, and remove the temporary context-menu item in
// SpatialCanvasControl.xaml. J's checker panel calls StagedWriterTaskExecutor (ICodeTaskExecutor) instead.
public static class StagedWriterCommands
{
    public static readonly RoutedUICommand Open = new("Write Code (Staged)…", nameof(Open), typeof(StagedWriterCommands));
}

/// <summary>Lets code without a window (the <see cref="ICodeTaskExecutor"/>) ask the main window's host to open the writer.</summary>
public sealed class StagedWriterOpener
{
    public Func<StagedWriterRequest, bool>? Handler { get; set; }

    public bool TryOpen(StagedWriterRequest request) => Handler?.Invoke(request) ?? false;
}

/// <summary>The staged writer as a code-task executor (for J's checker panel and other entry points).</summary>
public sealed class StagedWriterTaskExecutor(StagedWriterOpener opener) : ICodeTaskExecutor
{
    public string Id => "staged-writer";

    public string DisplayName => "Write code (staged, Claude Code review)…";

    public string Description => "Plan and write the change file by file in an isolated staging copy, let Claude Code review it in a terminal tab, then apply or discard.";

    public Task<CodeTaskExecutionStart> StartAsync(CodeTaskPacket packet, string? targetFolder, CancellationToken ct = default) =>
        Task.FromResult(opener.TryOpen(new StagedWriterRequest(packet, targetFolder))
            ? new CodeTaskExecutionStart(true, "Opened the staged writer.")
            : new CodeTaskExecutionStart(false, "The main window is not ready."));
}

/// <summary>Builds hosts for a window (holds the singletons the staged writer needs).</summary>
public sealed class StagedWriterHostFactory(
    IIsolatedWorkspace workspaces,
    IStagedCodeModel model,
    ClaudeCodeReviewLauncher launcher,
    TerminalSessionService terminals,
    INotificationCenter notifications,
    IClipboardPort clipboard,
    IShellLauncherPort shell,
    IUiDeliveryBus deliveryBus,
    StagedWriterOpener opener)
{
    public StagedWriterHost Attach(Window mainWindow, BoardViewModel board, Action<TerminalSession> revealTerminal) =>
        new(mainWindow, board, revealTerminal, this);

    internal StagedChangesWindow CreateWindow(BoardViewModel board, Action<TerminalSession> revealTerminal)
    {
        var dialog = new DialogViewModel(deliveryBus);
        var services = new StagedWriterServices(workspaces, model, launcher, terminals, dialog, notifications, clipboard, shell, new BoardStagedWriterBridge(board));
        var viewModel = new StagedChangesViewModel(services);
        viewModel.TerminalTabOpened += (_, session) => revealTerminal(session);
        return new StagedChangesWindow(viewModel, dialog);
    }

    internal StagedWriterOpener Opener => opener;
}

/// <summary>
/// Hooks the staged writer into the main window: handles <see cref="StagedWriterCommands.Open"/>, opens one
/// <see cref="StagedChangesWindow"/> per task, and closes them (keeping their staging copies for later clean-up) when the
/// main window closes. Keeps the window's own code-behind change to two lines.
/// </summary>
public sealed class StagedWriterHost : IDisposable
{
    private readonly Window _mainWindow;
    private readonly BoardViewModel _board;
    private readonly Action<TerminalSession> _revealTerminal;
    private readonly StagedWriterHostFactory _factory;
    private readonly CommandBinding _binding;
    private readonly List<StagedChangesWindow> _windows = [];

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
    }

    /// <summary>Opens the writer for a request (reusing a window that has not staged anything yet).</summary>
    public bool Open(StagedWriterRequest request)
    {
        StagedChangesWindow? window = _windows.FirstOrDefault(w => !w.ViewModel.IsStaged && !w.ViewModel.IsBusy);
        if (window is null)
        {
            window = _factory.CreateWindow(_board, _revealTerminal);
            window.Closed += (_, _) => _windows.Remove(window);
            _windows.Add(window);
            window.Show();
        }

        window.ViewModel.LoadTask(request.Packet, request.TargetFolder);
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
            CanvasItemViewModel card => FromCard(card, _board),
            string path => new StagedWriterRequest(CodeTaskPacket.Empty, path),
            _ => new StagedWriterRequest(CodeTaskPacket.Empty, null)
        };
        Open(request);
        e.Handled = true;
    }

    /// <summary>
    /// A request from a card: a FolderShortcut card gives the target folder; a text, code or list card gives the task (its
    /// title and text; unchecked task rows become acceptance criteria). Secret cards never contribute text.
    /// </summary>
    // WAVE2-MERGE: J's task packet extractor replaces this minimal card → packet mapping.
    public static StagedWriterRequest FromCard(CanvasItemViewModel card, BoardViewModel? board)
    {
        if (card.IsFolderShortcutCard)
        {
            return new StagedWriterRequest(CodeTaskPacket.Empty, card.ResolvedFilePath ?? card.TextContent);
        }

        if (card.ItemType == CanvasItemType.Secret)
        {
            return new StagedWriterRequest(CodeTaskPacket.Empty with { Context = [new CodeTaskContextItem(card.Title, "Secret", string.Empty, IsSecret: true)] }, null);
        }

        string text = card.TextContent ?? string.Empty;
        var criteria = new List<string>();
        if (card.IsTaskListCard)
        {
            criteria.AddRange(card.TaskListRows.Where(r => !r.IsChecked && !string.IsNullOrWhiteSpace(r.Text)).Select(r => r.Text.Trim()));
            text = string.Join(Environment.NewLine, card.TaskListRows.Select(r => (r.IsChecked ? "- [x] " : "- [ ] ") + r.Text));
        }
        else if (card.IsBulletListCard)
        {
            text = string.Join(Environment.NewLine, card.BulletRows.Select(r => "- " + r.Text));
        }

        string? folder = board?.Items.FirstOrDefault(i => i.IsFolderShortcutCard) is { } folderCard
            && board.Items.Count(i => i.IsFolderShortcutCard) == 1
            ? folderCard.ResolvedFilePath ?? folderCard.TextContent
            : null;
        var packet = new CodeTaskPacket(card.Title, text, criteria, [], board?.ActiveBoard?.Id, card.Id);
        return new StagedWriterRequest(packet, folder);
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
        _mainWindow.CommandBindings.Remove(_binding);
        _mainWindow.Closed -= OnMainWindowClosed;
        if (_factory.Opener.Handler == Open)
        {
            _factory.Opener.Handler = null;
        }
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
    /// <summary>Registers the isolated workspace, the coder model adapter, the Claude Code launcher and the staged writer host factory.</summary>
    public static IServiceCollection AddMaswaddaStagedWriter(this IServiceCollection services)
    {
        services.AddSingleton<IIsolatedWorkspace>(sp => new GitOrCopyIsolatedWorkspace(
            sp.GetRequiredService<MaswaddaStorageOptions>(),
            sp.GetService<ILogger<GitOrCopyIsolatedWorkspace>>()));
        services.AddSingleton<IStagedCodeModel>(sp => sp.GetService<IdrakModelLocator>() is null
            ? new UnavailableStagedCodeModel()
            : ActivatorUtilities.CreateInstance<IdrakStagedCodeModel>(sp));
        services.AddSingleton(sp => new ClaudeCodeReviewLauncher(sp.GetRequiredService<TerminalSessionService>()));
        services.AddSingleton<StagedWriterOpener>();
        services.AddSingleton<ICodeTaskExecutor, StagedWriterTaskExecutor>();
        services.AddSingleton<StagedWriterHostFactory>();
        return services;
    }
}
