using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Elements;

/// <summary>
/// Frame: a titled container behind the cards inside it. Replaces the placeholder that kept migrated SectionHeader
/// cards loading. Creating a frame while cards are selected frames the selection, and every selected card offers
/// "Frame the Selection" (an <see cref="ICardActionProvider"/>, registered by the board from the registry).
/// </summary>
public sealed class FrameElementDefinition : ElementDefinition, ICardActionProvider
{
    public override CanvasItemType Type => CanvasItemType.Frame;
    public override string DisplayName => "Frame";
    public override IReadOnlyList<string> OtherNames => ["container", "section", "group", "box", "إطار", "قسم"];
    public override string Description => "Titled container: moving it moves the cards inside, folding hides them. With cards selected, frames the selection";
    public override string BadgeColor => "#6366F1";
    public override string IconKey => "IconElementFrame";
    public override ElementCategory Category => ElementCategory.Structure;
    public override int SliderOrder => 10;
    public override Size DefaultSize => new(FrameElementCore.DefaultWidth, FrameElementCore.DefaultHeight);

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.TextFormatting | ElementCapabilities.EditableText | ElementCapabilities.Direction;

    public override string? ResourceDictionaryPath => "Elements/Frame/FrameElement.xaml";

    /// <summary>Plain text (a migrated SectionHeader body) loads as the frame description.</summary>
    public override IPersistedElementCore? LoadCore(string? storedText) => FrameElementCore.Load(storedText);

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new FrameElementViewModel(this, model, services);

    /// <summary>With cards selected, wraps them ("Frame the selection"); otherwise a frame at the viewport centre.</summary>
    public override async Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<CanvasItemViewModel> selected = context.Board.GetSelectedItems().Where(i => !FrameMembership.IsHidden(i.Id)).ToList();
        return selected.Count > 0
            ? await FrameSelectionAsync(context.Board, selected)
            : await base.CreateNewAsync(context);
    }

    /// <summary>"Frame the Selection" on every selected card (popover, context menu, command palette).</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        if (!element.IsSelected)
        {
            return;
        }

        BoardViewModel board = context.Board;
        List<CanvasItemViewModel> selected = board.GetSelectedItems().Where(i => !FrameMembership.IsHidden(i.Id)).ToList();
        if (selected.Count == 0 || (selected.Count == 1 && selected[0] is FrameElementViewModel))
        {
            return;
        }

        actions.Add(new ActionDescriptor(
            "frame.wrapSelection",
            selected.Count == 1 ? "Put in a Frame" : $"Frame the Selection ({selected.Count} cards)",
            new AsyncRelayCommand(() => FrameSelectionAsync(board, selected), onError: ex => System.Diagnostics.Debug.WriteLine(ex)))
        {
            Group = ActionGroups.Arrange,
            Order = 30,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IconKey = IconKey,
            ToolTip = "Wrap the selected cards in a new frame placed behind them"
        });
    }

    /// <summary>
    /// "Frame the selection": a new frame around <paramref name="items"/> (padding plus room for the header), placed
    /// behind them.
    /// </summary>
    public static async Task<CanvasItemViewModel?> FrameSelectionAsync(BoardViewModel board, IReadOnlyList<CanvasItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return null;
        }

        CanvasRect bounds = FrameElementCore.BoundsAround(items.Select(i => CanvasRect.Create(i.X, i.Y, i.Width, i.EffectiveHeight)));
        CanvasItemViewModel? created = await board.CreateElementAtAsync(
            CanvasItemType.Frame,
            bounds.X,
            bounds.Y,
            title: "Frame",
            enterEditMode: false,
            size: new Size(bounds.Width, bounds.Height));
        if (created is FrameElementViewModel frame)
        {
            await frame.SendBehindMembersAsync();
        }

        return created;
    }
}

/// <summary>
/// Frame element: description (a migrated SectionHeader's text), fill tint and membership. Its members are the cards
/// whose centre lies inside it (<see cref="FrameElementCore.GetMembers"/>). Dragging the frame moves its unselected
/// members by the same distance; folding hides the members (kept across reloads) and unfolding shows them again.
/// </summary>
public sealed class FrameElementViewModel : CoreElementViewModel<FrameElementCore>
{
    /// <summary>Fill tints offered by the "Frame Fill" action (label, hex; empty = none).</summary>
    public static IReadOnlyList<(string Label, string Value)> FillOptions { get; } =
    [
        ("None", string.Empty),
        ("Blue", "#3B82F6"),
        ("Green", "#22C55E"),
        ("Amber", "#F59E0B"),
        ("Rose", "#F43F5E"),
        ("Violet", "#8B5CF6"),
        ("Slate", "#64748B")
    ];

    private static readonly TimeSpan GestureGap = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan MemberSaveDelay = TimeSpan.FromMilliseconds(400);

    private string? _frameDescription;
    private double _lastX;
    private double _lastY;
    private bool _wasCollapsed;
    private bool _initialized;
    private bool _suppressMemberMove;
    private bool _deselecting;
    private DateTime _lastMoveAtUtc = DateTime.MinValue;
    private List<CanvasItemViewModel> _moveMembers = [];
    private readonly HashSet<CanvasItemViewModel> _unsavedMembers = [];
    private CancellationTokenSource? _memberSave;
    private BoardViewModel? _board;
    private int _memberCount;

    public FrameElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        SetFillCommand = new AsyncRelayCommand<string>(SetFillAsync, onError: ex => Notifications.ReportCrash("Frame Fill", ex));
        FitToMembersCommand = new AsyncRelayCommand(FitToMembersAsync, onError: ex => Notifications.ReportCrash("Fit Frame", ex));
        SendBehindMembersCommand = new AsyncRelayCommand(SendBehindMembersAsync, onError: ex => Notifications.ReportCrash("Frame", ex));
        PropertyChanged += OnSelfPropertyChanged;
    }

    public ICommand SetFillCommand { get; }

    public ICommand FitToMembersCommand { get; }

    public ICommand SendBehindMembersCommand { get; }

    /// <summary>The frame's description (a migrated SectionHeader's banner text).</summary>
    public string? FrameDescription
    {
        get => _frameDescription;
        set
        {
            if (SetProperty(ref _frameDescription, value))
            {
                OnPropertyChanged(nameof(HasDescription));
            }
        }
    }

    public bool HasDescription => !string.IsNullOrWhiteSpace(_frameDescription);

    public string? FillColor => Frame.FillColor;

    /// <summary>The fill as a translucent tint (#26RRGGBB) for the frame body; null without a fill.</summary>
    public string? FillTint =>
        ColorValue.TryParse(Frame.FillColor, out ColorValue color) ? $"#26{color.ToHex().TrimStart('#')[..6]}" : null;

    public bool HasFill => FillTint is not null;

    /// <summary>How many cards the frame holds (hidden ones included while folded).</summary>
    public int MemberCount
    {
        get => _memberCount;
        private set
        {
            if (SetProperty(ref _memberCount, value))
            {
                OnPropertyChanged(nameof(MemberSummary));
            }
        }
    }

    public string MemberSummary => MemberCount switch
    {
        0 => IsCollapsed ? "Folded" : "Empty: drop cards here",
        1 => IsCollapsed ? "1 card hidden" : "1 card",
        _ => IsCollapsed ? $"{MemberCount} cards hidden" : $"{MemberCount} cards"
    };

    private FrameElementCore Frame => ElementCore;

    private BoardViewModel? Board => _board ?? Host?.CreateActionContext().Board;

    /// <summary>The members right now: the hidden cards while folded, otherwise the cards inside the frame's bounds.</summary>
    public IReadOnlyList<CanvasItemViewModel> GetMembers() => GetMembers(CanvasRect.Create(X, Y, Width, Height));

    /// <summary>Saves member positions moved by a drag now (normally done shortly after the drag ends).</summary>
    public async Task FlushMemberMovesAsync()
    {
        _memberSave?.Cancel();
        List<CanvasItemViewModel> moved = [.. _unsavedMembers];
        _unsavedMembers.Clear();
        if (moved.Count > 0 && Board is { } board)
        {
            await board.SaveMovedItemsAsync(moved);
        }
    }

    /// <summary>Places the frame behind every card inside it (frames sit behind their members).</summary>
    public async Task SendBehindMembersAsync()
    {
        IReadOnlyList<CanvasItemViewModel> members = GetMembers();
        int z = FrameElementCore.ZIndexBehind(members.Select(m => m.ZIndex), ZIndex);
        MemberCount = members.Count;
        if (z == ZIndex)
        {
            return;
        }

        Model.SetZIndex(z, DateTimeOffset.UtcNow);
        ZIndex = z;
        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.edit", "Edit Description", context.Board.EditPrimaryCommand);
    }

    /// <summary>The frame heading and description followed by each member's Markdown, top to bottom.</summary>
    public override string ToMarkdown() => MarkdownOf(m => m.ToMarkdown());

    private string MarkdownOf(Func<CanvasItemViewModel, string> memberText) =>
        Frame.ToMarkdown(Title, OrderedMembers().Select(m => m is FrameElementViewModel nested ? nested.Frame.ToMarkdown(nested.Title) : memberText(m)));

    /// <summary>The description followed by each member's plain text, top to bottom.</summary>
    public override string ToPlainText() => PlainTextOf(m => m.ToPlainText());

    // The whole text is filled once, so a value is never read again; "{{" in code members is kept apart meanwhile.
    public override string ToFilledMarkdown() => FilledMarkdown(MarkdownOf(m => AsWritten(m, m.ToMarkdown()))).Replace(Apart, "{{", StringComparison.Ordinal);

    public override string ToFilledPlainText() => Filled(PlainTextOf(m => AsWritten(m, m.ToPlainText()))).Replace(Apart, "{{", StringComparison.Ordinal);

    private const string Apart = "{\uFFFF{";

    private static string AsWritten(CanvasItemViewModel member, string text) => member.FillsBody ? text : text.Replace("{{", Apart, StringComparison.Ordinal);

    private string PlainTextOf(Func<CanvasItemViewModel, string> memberText) =>
        Frame.ToPlainText(OrderedMembers().Select(m => m is FrameElementViewModel nested
            ? string.Join('\n', new[] { nested.Title, nested.Frame.ToPlainText() }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : memberText(m)));

    /// <summary>Quick Open matches the frame by its title and description (members are matched on their own).</summary>
    public override string SearchText =>
        string.Join('\n', new[] { Title, Frame.Description }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public override string? AiContextText => string.IsNullOrWhiteSpace(Frame.Description) ? Title : $"{Title}\n{Frame.Description}";

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        AttachBoard(Host?.CreateActionContext().Board);
    }

    protected override void LoadElementData()
    {
        base.LoadElementData();
        _lastX = X;
        _lastY = Y;
        _wasCollapsed = IsCollapsed;
        ApplyHiddenMembers();
        _initialized = true;
    }

    /// <summary>Description and fill from the core (load, or an outside change such as undo).</summary>
    protected override void OnCoreReloaded()
    {
        FrameDescription = Frame.Description;
        NotifyFill();
    }

    protected override void WriteElementData()
    {
        Frame.SetDescription(FrameDescription);
        base.WriteElementData();
    }

    protected override string ContentName => "its description";

    protected override string? ClearNote => "The cards inside the frame aren't touched.";

    /// <summary>The tint stays, and so do the cards that a folded frame hides.</summary>
    protected override string? EmptyContent => new FrameElementCore(Frame.Data with { Description = null }).Save();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add("card.edit", "Edit Description", context.Board.EditPrimaryCommand, ActionGroups.Open, 10, Everywhere, iconKey: "IconEdit");
        actions.Add(new ActionDescriptor("frame.fill", "Frame Fill")
        {
            Group = ActionGroups.Format,
            Order = 5,
            Placement = Everywhere,
            ToolTip = "Tint the frame's area",
            Children = FillOptions.Select(o => Child(
                $"frame.fill.{(o.Value.Length == 0 ? "none" : o.Label.ToLowerInvariant())}",
                o.Label,
                SetFillCommand,
                o.Value,
                string.Equals(o.Value, Frame.FillColor ?? string.Empty, StringComparison.OrdinalIgnoreCase))).ToList()
        });
        actions.Add("frame.fit", "Fit Frame to Its Cards", FitToMembersCommand, ActionGroups.Element, 0, Everywhere,
            toolTip: "Resize the frame around the cards inside it");
        actions.Add("frame.sendBehind", "Send Frame Behind Its Cards", SendBehindMembersCommand, ActionGroups.Arrange, 20,
            ActionPlacement.ContextMenu | ActionPlacement.CommandPalette);
    }

    protected override void OnDisposing()
    {
        PropertyChanged -= OnSelfPropertyChanged;
        AttachBoard(null);
        _memberSave?.Cancel();
        _memberSave?.Dispose();
        _memberSave = null;
        FrameMembership.ClearHidden(Id);
        base.OnDisposing();
    }

    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(X):
                OnMoved(X - _lastX, 0);
                _lastX = X;
                break;
            case nameof(Y):
                OnMoved(0, Y - _lastY);
                _lastY = Y;
                break;
            case nameof(IsCollapsed):
                OnFoldChanged();
                break;
            case nameof(IsSelected) when IsSelected:
                MemberCount = GetMembers().Count;
                break;
        }
    }

    /// <summary>Moves the members along with a drag of the frame (not on resize, refresh or nested moves).</summary>
    private void OnMoved(double dx, double dy)
    {
        if (!_initialized || _suppressMemberMove || FrameMembership.IsMovingMembers || (dx == 0 && dy == 0) || !IsSelected)
        {
            return;
        }

        // An 8-direction resize from the left/top edge moves the frame too: the model already has the new size then.
        if (Math.Abs(Model.Bounds.Width - Width) > 0.01 || Math.Abs(Model.Bounds.Height - Height) > 0.01 || Board is not { } board)
        {
            return;
        }

        DateTime now = DateTime.UtcNow;
        if (now - _lastMoveAtUtc > GestureGap)
        {
            CanvasRect before = CanvasRect.Create(X - dx, Y - dy, Width, Height);
            _moveMembers = GetMembers(before, board).Where(m => !m.IsSelected).ToList();
        }

        _lastMoveAtUtc = now;
        if (_moveMembers.Count == 0)
        {
            return;
        }

        FrameMembership.IsMovingMembers = true;
        try
        {
            DateTimeOffset stamp = DateTimeOffset.UtcNow;
            foreach (CanvasItemViewModel member in _moveMembers)
            {
                member.UpdatePositionFromDrag(member.X + dx, member.Y + dy, stamp);
                _unsavedMembers.Add(member);
            }
        }
        finally
        {
            FrameMembership.IsMovingMembers = false;
        }

        ScheduleMemberSave();
    }

    private void ScheduleMemberSave()
    {
        _memberSave?.Cancel();
        _memberSave?.Dispose();
        _memberSave = new CancellationTokenSource();
        _ = SaveMembersLaterAsync(_memberSave.Token);
    }

    private async Task SaveMembersLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(MemberSaveDelay, ct);
            await DeliveryBus.RunOnUiAsync(async () => await FlushMemberMovesAsync(), ct);
        }
        catch (OperationCanceledException)
        {
            // A later move rescheduled the save.
        }
    }

    /// <summary>Folding hides the members (remembered in the frame's data); unfolding shows them again.</summary>
    private void OnFoldChanged()
    {
        if (!_initialized || IsCollapsed == _wasCollapsed)
        {
            return;
        }

        _wasCollapsed = IsCollapsed;
        if (IsCollapsed)
        {
            IEnumerable<FrameLayoutItem> layout = Board is { } board ? Layout(board) : [];
            IReadOnlyList<Guid> hidden = Frame.Fold(Id, CanvasRect.Create(X, Y, Width, Height), layout);
            FrameMembership.SetHidden(Id, hidden);
            MemberCount = hidden.Count;
            DeselectHiddenMembers();
        }
        else
        {
            Frame.Unfold();
            FrameMembership.ClearHidden(Id);
            MemberCount = GetMembers().Count;
        }

        // The fold is saved by whoever toggled it (the board persists the whole model); keep the text in step.
        WriteElementData();
        Model.UpdateText(TextContent, DateTimeOffset.UtcNow);
        OnPropertyChanged(nameof(MemberSummary));
    }

    private void ApplyHiddenMembers()
    {
        if (IsCollapsed && Frame.HasHiddenChildren)
        {
            FrameMembership.SetHidden(Id, Frame.Data.CollapsedChildIds);
            MemberCount = Frame.Data.CollapsedChildIds.Count;
        }
        else
        {
            FrameMembership.ClearHidden(Id);
        }
    }

    private IReadOnlyList<CanvasItemViewModel> GetMembers(CanvasRect bounds, BoardViewModel? board = null)
    {
        board ??= Board;
        if (board is null)
        {
            return [];
        }

        if (IsCollapsed && Frame.HasHiddenChildren)
        {
            HashSet<Guid> hidden = [.. Frame.Data.CollapsedChildIds];
            return board.Items.Where(i => hidden.Contains(i.Id)).ToList();
        }

        HashSet<Guid> ids = [.. FrameElementCore.GetMembers(Id, bounds, Layout(board))];
        return board.Items.Where(i => ids.Contains(i.Id)).ToList();
    }

    private IEnumerable<CanvasItemViewModel> OrderedMembers() =>
        GetMembers().OrderBy(m => m.Y).ThenBy(m => m.X);

    private IEnumerable<FrameLayoutItem> Layout(BoardViewModel board) =>
        board.Items
            .Where(i => i.Id != Id && !FrameMembership.IsHiddenByOtherFrame(i.Id, Id))
            .Select(i => new FrameLayoutItem(i.Id, CanvasRect.Create(i.X, i.Y, i.Width, i.EffectiveHeight)))
            .ToList();

    private async Task SetFillAsync(string? hex)
    {
        await ApplyAsync(core => core.SetFillColor(hex), reload: false);
        NotifyFill();
    }

    private async Task FitToMembersAsync()
    {
        IReadOnlyList<CanvasItemViewModel> members = GetMembers();
        if (members.Count == 0 || IsCollapsed)
        {
            Notifications.Publish("Fit Frame", IsCollapsed ? "Unfold the frame first." : "There are no cards inside this frame.");
            return;
        }

        CanvasRect bounds = FrameElementCore.BoundsAround(members.Select(m => CanvasRect.Create(m.X, m.Y, m.Width, m.EffectiveHeight)));
        _suppressMemberMove = true;
        try
        {
            UpdateBoundsFromResize(bounds.X, bounds.Y, bounds.Width, bounds.Height, DateTimeOffset.UtcNow);
        }
        finally
        {
            _suppressMemberMove = false;
        }

        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }

        await SendBehindMembersAsync();
    }

    private void AttachBoard(BoardViewModel? board)
    {
        if (ReferenceEquals(_board, board))
        {
            return;
        }

        if (_board is not null)
        {
            _board.PropertyChanged -= OnBoardPropertyChanged;
        }

        _board = board;
        if (_board is not null)
        {
            _board.PropertyChanged += OnBoardPropertyChanged;
        }
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.HasSelection) && IsCollapsed)
        {
            DeselectHiddenMembers();
        }
    }

    /// <summary>Hidden members never stay selected (Select All or a marquee over the folded area cannot pick them).</summary>
    private void DeselectHiddenMembers()
    {
        if (_deselecting || Board is not { } board)
        {
            return;
        }

        _deselecting = true;
        try
        {
            foreach (CanvasItemViewModel item in board.Items.Where(i => i.IsSelected && FrameMembership.IsHidden(i.Id)).ToList())
            {
                board.SelectItem(item, additive: true);
            }
        }
        finally
        {
            _deselecting = false;
        }
    }

    private void NotifyFill()
    {
        OnPropertyChanged(nameof(FillColor));
        OnPropertyChanged(nameof(FillTint));
        OnPropertyChanged(nameof(HasFill));
    }
}

/// <summary>
/// Which cards folded frames hide right now (UI thread). The canvas binds each card's and connection's visibility to it
/// (<see cref="VisibilityConverter"/> over the item id and <see cref="Version"/>), so frames need no other shared hook.
/// </summary>
public static class FrameMembership
{
    private static readonly Dictionary<Guid, HashSet<Guid>> HiddenByFrame = [];
    private static int _version;

    /// <summary>Raised when <see cref="Version"/> changes (WPF static-property binding).</summary>
    public static event EventHandler<PropertyChangedEventArgs>? StaticPropertyChanged;

    /// <summary>Changes whenever the hidden set changes; bindings use it to re-evaluate visibility.</summary>
    public static int Version => _version;

    /// <summary>True while a frame moves its members (nested frames must not move theirs again).</summary>
    internal static bool IsMovingMembers { get; set; }

    /// <summary>Converts (item id, version) to Collapsed for hidden cards, Visible otherwise.</summary>
    public static IMultiValueConverter VisibilityConverter { get; } = new HiddenToVisibilityConverter();

    /// <summary>Converts (source id, target id, version) of a connection to Collapsed when either end is hidden.</summary>
    public static IMultiValueConverter ConnectionVisibilityConverter { get; } = new HiddenToVisibilityConverter();

    public static bool IsHidden(Guid itemId) => HiddenByFrame.Values.Any(set => set.Contains(itemId));

    public static bool IsHiddenByOtherFrame(Guid itemId, Guid frameId) =>
        HiddenByFrame.Any(pair => pair.Key != frameId && pair.Value.Contains(itemId));

    public static void SetHidden(Guid frameId, IEnumerable<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        HashSet<Guid> set = [.. itemIds];
        if (set.Count == 0)
        {
            ClearHidden(frameId);
            return;
        }

        HiddenByFrame[frameId] = set;
        Bump();
    }

    public static void ClearHidden(Guid frameId)
    {
        if (HiddenByFrame.Remove(frameId))
        {
            Bump();
        }
    }

    private static void Bump()
    {
        _version++;
        StaticPropertyChanged?.Invoke(null, new PropertyChangedEventArgs(nameof(Version)));
    }

    private sealed class HiddenToVisibilityConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
            values.OfType<Guid>().Any(IsHidden) ? Visibility.Collapsed : Visibility.Visible;

        public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
