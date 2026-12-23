using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>A card row in the table-of-contents tree; clicking it centres the canvas on the card.</summary>
public sealed class TocCardViewModel
{
    public TocCardViewModel(Guid itemId, string title, Func<Guid, Task> jump)
    {
        ItemId = itemId;
        Title = string.IsNullOrWhiteSpace(title) ? "Untitled" : title;
        JumpCommand = new AsyncRelayCommand(() => jump(itemId));
    }

    public Guid ItemId { get; }
    public string Title { get; }
    public ICommand JumpCommand { get; }
}

/// <summary>A proposed group in the Organize panel (also a foldable node of the TOC tree).</summary>
public sealed class OrganizerGroupViewModel : ObservableObject
{
    private string _label;
    private bool _isExpanded = true;

    public OrganizerGroupViewModel(OrganizerGroup group, IReadOnlyDictionary<Guid, string> titles, Func<Guid, Task> jump)
    {
        Index = group.Index;
        _label = group.Label;
        Keywords = group.Keywords.Count > 0 ? string.Join(", ", group.Keywords) : "—";
        IsUnread = group.IsUnread;
        LabelFromModel = group.LabelFromModel;
        Brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(SpatialOrganizerService.ColorOf(group.Index)));
        Brush.Freeze();
        Cards = new ObservableCollection<TocCardViewModel>(group.ItemIds.Select(id => new TocCardViewModel(id, titles.GetValueOrDefault(id, "Untitled"), jump)));
    }

    public int Index { get; }
    public string Keywords { get; }
    public bool IsUnread { get; }
    public bool LabelFromModel { get; private set; }
    public SolidColorBrush Brush { get; }
    public ObservableCollection<TocCardViewModel> Cards { get; }
    public string CountText => Cards.Count == 1 ? "1 card" : $"{Cards.Count} cards";
    public string LabelSourceText => LabelFromModel ? "Named by the tiny chat model" : "Named from top keywords";

    public string Label
    {
        get => _label;
        private set => SetProperty(ref _label, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public void Rename(string label, bool fromModel)
    {
        Label = label;
        LabelFromModel = fromModel;
        OnPropertyChanged(nameof(LabelSourceText));
    }
}

/// <summary>
/// Organize tab (L3.12 + L3.05): analyse → preview ghost positions on the canvas → Apply (one undo step) or
/// Discard; or insert a table-of-contents TreeView card. The group tree doubles as a live TOC whose rows jump to cards.
/// </summary>
public sealed class OrganizerPanelViewModel : ObservableObject
{
    private readonly ICanvasIntelligenceHost _host;
    private readonly SpatialOrganizerService _organizer;
    private readonly CardEmbeddingIndex _index;

    private OrganizerPlan? _plan;
    private bool _isPreviewVisible;
    private bool _addHeadings = true;
    private bool _nameWithModel = true;
    private string _statusText = "Groups this pad's cards by topic and proposes a tidy layout. Nothing moves until you press Apply.";
    private string _modeText = string.Empty;

    public OrganizerPanelViewModel(ICanvasIntelligenceHost host, SpatialOrganizerService organizer, CardEmbeddingIndex index)
    {
        _host = host;
        _organizer = organizer;
        _index = index;
        AnalyzeCommand = new AsyncRelayCommand(AnalyzeAsync);
        ApplyCommand = new AsyncRelayCommand(ApplyAsync, () => HasPlan);
        DiscardCommand = new RelayCommand(Discard, () => HasPlan);
        InsertTocCommand = new AsyncRelayCommand(InsertTableOfContentsAsync);
    }

    public ObservableCollection<OrganizerGroupViewModel> Groups { get; } = [];
    public ObservableCollection<string> Notes { get; } = [];

    public ICommand AnalyzeCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand DiscardCommand { get; }
    public ICommand InsertTocCommand { get; }

    /// <summary>The plan drawn by the canvas preview overlay (null hides it).</summary>
    public OrganizerPlan? PreviewPlan => IsPreviewVisible ? _plan : null;

    public bool HasPlan => _plan is not null;

    public bool IsPreviewVisible
    {
        get => _isPreviewVisible;
        set
        {
            if (SetProperty(ref _isPreviewVisible, value && _plan is not null))
            {
                OnPropertyChanged(nameof(PreviewPlan));
            }
        }
    }

    /// <summary>Also add a heading card above each group when applying.</summary>
    public bool AddHeadings
    {
        get => _addHeadings;
        set => SetProperty(ref _addHeadings, value);
    }

    /// <summary>Ask the tiny chat model for short group titles (keywords otherwise).</summary>
    public bool NameWithModel
    {
        get => _nameWithModel;
        set => SetProperty(ref _nameWithModel, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>How similarity was measured and why (the can-run message).</summary>
    public string ModeText
    {
        get => _modeText;
        private set => SetProperty(ref _modeText, value);
    }

    public Task AnalyzeAsync()
    {
        if (_host.ActiveBoardId is not { } boardId)
        {
            _host.Notify("Organize", "Open a pad first.");
            return Task.CompletedTask;
        }

        return _host.RunAsync("Organizing pad", async (progress, ct) =>
        {
            OrganizerPlan plan = await _organizer.ProposeAsync(boardId, progress, _host.ForcedMode, ct);
            SetPlan(plan);
            StatusText = $"{plan.Groups.Count} group(s) proposed for {plan.Placements.Count} card(s). The dashed outlines on the canvas show where each card would go.";

            if (NameWithModel && plan.Groups.Any(g => !g.IsUnread))
            {
                Dictionary<Guid, string> texts = _host.Board.Items
                    .Select(i => (i.Id, Text: _index.IndexTextOf(i.Model)))
                    .Where(t => t.Text is not null)
                    .ToDictionary(t => t.Id, t => t.Text!);
                (OrganizerPlan named, string? message) = await _organizer.NameGroupsWithModelAsync(plan, texts, progress, ct);
                if (ReferenceEquals(_plan, plan))
                {
                    _plan = named;
                    foreach (OrganizerGroup group in named.Groups)
                    {
                        Groups.FirstOrDefault(g => g.Index == group.Index)?.Rename(group.Label, group.LabelFromModel);
                    }

                    OnPropertyChanged(nameof(PreviewPlan));
                }

                if (message is not null)
                {
                    Notes.Add(message);
                }
            }
        });
    }

    public Task InsertTableOfContentsAsync()
    {
        if (_host.ActiveBoardId is not { } boardId)
        {
            _host.Notify("Table of contents", "Open a pad first.");
            return Task.CompletedTask;
        }

        return _host.RunAsync("Building table of contents", async (progress, ct) =>
        {
            OrganizerPlan plan = _plan is { } existing && existing.BoardId == boardId
                ? existing
                : await _organizer.ProposeAsync(boardId, progress, _host.ForcedMode, ct);
            if (_plan is null)
            {
                SetPlan(plan);
                IsPreviewVisible = false;
            }

            CardGraphResult result = await _organizer.CreateTableOfContentsAsync(plan, ct);
            _host.Notify("Table of contents added", "A foldable TreeView card was placed left of the pad's content. Undo removes it.", ToastSeverity.Success);
            if (result.PrimaryItemId is { } tocId)
            {
                await _host.ShowCardAsync(boardId, tocId);
            }
        });
    }

    /// <summary>Drops the proposal when a change touched any card it places (pure additions, like a TOC card, keep it).</summary>
    public void OnCanvasChanged(CanvasChangeSet change)
    {
        if (_plan is null)
        {
            return;
        }

        HashSet<Guid> planned = _plan.Placements.Select(p => p.ItemId).ToHashSet();
        if (change.ItemsBefore.Any(i => planned.Contains(i.Id)) || change.ItemsAfter.Any(i => planned.Contains(i.Id)))
        {
            Discard();
            StatusText = "Cards in the proposal changed, so it was discarded. Press Analyze pad again.";
        }
    }

    private async Task ApplyAsync()
    {
        if (_plan is not { } plan)
        {
            return;
        }

        await _host.RunAsync("Applying layout", async (_, ct) =>
        {
            CardGraphResult result = await _organizer.ApplyAsync(plan, AddHeadings, ct);
            ClearPlan();
            StatusText = $"Layout applied ({result.Change.ItemsAfter.Count} card(s) placed). Undo puts everything back.";
            _host.Notify("Pad organized", "Cards were grouped by topic. Use Undo in the drawer footer to revert.", ToastSeverity.Success);
        });
    }

    private void Discard()
    {
        ClearPlan();
        StatusText = "Proposal discarded; nothing was moved.";
    }

    private Task JumpToCardAsync(Guid itemId) =>
        _host.ActiveBoardId is not { } boardId
            ? Task.CompletedTask
            : _host.ShowCardAsync(_plan?.BoardId ?? boardId, itemId);

    private void SetPlan(OrganizerPlan plan)
    {
        _plan = plan;
        Dictionary<Guid, string> titles = plan.Placements.ToDictionary(p => p.ItemId, p => p.Title);
        Groups.Clear();
        foreach (OrganizerGroup group in plan.Groups)
        {
            Groups.Add(new OrganizerGroupViewModel(group, titles, JumpToCardAsync));
        }

        Notes.Clear();
        foreach (string note in plan.Notes)
        {
            Notes.Add(note);
        }

        ModeText = plan.StatusMessage;
        OnPropertyChanged(nameof(HasPlan));
        IsPreviewVisible = true;
        OnPropertyChanged(nameof(PreviewPlan));
        NotifyCommands(ApplyCommand, DiscardCommand);
    }

    private void ClearPlan()
    {
        _plan = null;
        IsPreviewVisible = false;
        Groups.Clear();
        Notes.Clear();
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(PreviewPlan));
        NotifyCommands(ApplyCommand, DiscardCommand);
    }
}
