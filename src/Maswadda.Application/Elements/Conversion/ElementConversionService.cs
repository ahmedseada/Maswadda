using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Plans every conversion through <see cref="ElementContent"/>: convert cards in place, combine several cards into one,
/// split one card into many, and turn selected text into a new card. Plans are <see cref="CardGraphChange"/>s; nothing is
/// applied here: the board writes a plan through the shared <see cref="CardGraph.ICardGraphRewriter"/>, which records it
/// as one step of the per-pad undo history. Connection lines are re-pointed by the shared <see cref="ConnectionRepointer"/>.
/// </summary>
public sealed class ElementConversionService
{
    private const int PreviewLines = 8;
    private const int PreviewChars = 420;

    private static readonly HashSet<string> GenericTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Note", "Quick Text", "Untitled", "Code Snippet", "Code", "AI Note", "Bullet List", "Bullets", "List", "Tree View", "Tree",
        "Task List", "Tasks", "Text", "Link", "Table", "Piece", "Combined"
    };

    private readonly ElementConversionRegistry _registry;
    private readonly IDateTimeProvider _clock;
    private readonly ISecretProtector? _secretProtector;

    public ElementConversionService(
        ElementConversionRegistry registry,
        IDateTimeProvider clock,
        ISecretProtector? secretProtector = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _secretProtector = secretProtector;
    }

    public ElementConversionRegistry Registry => _registry;

    public ElementConversionContext CreateContext(Guid? sourceItemId = null) => new(_clock, _secretProtector, null, sourceItemId);

    /// <summary>Display name of a type ("Task list"), or the enum name when it is not registered.</summary>
    public string DisplayName(CanvasItemType type) => _registry.Find(type)?.DisplayName ?? type.ToString();

    /// <summary>The card as neutral content (Secret: <see cref="ElementContent.Sensitive"/>).</summary>
    public ElementContent ReadContent(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.ItemType == CanvasItemType.Secret)
        {
            return ElementContent.Sensitive;
        }

        IElementContentAdapter? adapter = _registry.Find(card.ItemType);
        return adapter?.ToContent(card, CreateContext(card.Id)) ?? ElementContent.Empty;
    }

    /// <summary>Why the card cannot be converted at all (Secret, media, drawings, unknown types); null when it can.</summary>
    public string? WhyNotConvertible(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.ItemType == CanvasItemType.Secret)
        {
            return ConversionMessages.SecretRefused;
        }

        IElementContentAdapter? adapter = _registry.Find(card.ItemType);
        return adapter is null ? "This card type can't be converted yet." : adapter.SourceBlockReason;
    }

    // ── Convert in place ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every target for the selected cards (the cards' own type excluded), with fidelity, reason and preview.</summary>
    public IReadOnlyList<ConversionOption> GetConvertOptions(IReadOnlyList<CanvasItem> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return _registry.Targets
            .Where(t => !cards.All(c => c.ItemType == t.Type))
            .Select(t => EvaluateConvert(cards, t.Type))
            .ToList();
    }

    /// <summary>Evaluates converting every card to <paramref name="target"/>; with several cards the worst result wins.</summary>
    public ConversionOption EvaluateConvert(IReadOnlyList<CanvasItem> cards, CanvasItemType target)
    {
        ArgumentNullException.ThrowIfNull(cards);
        IElementContentAdapter? adapter = _registry.Find(target);
        string name = adapter?.DisplayName ?? target.ToString();
        if (adapter is null || cards.Count == 0)
        {
            return ConversionOption.Unsupported(target, name, "Nothing to convert.");
        }

        var results = cards.Where(c => c.ItemType != target).Select(c => EvaluateOne(c, adapter)).ToList();
        List<ConversionOption> usable = results.Where(r => r.IsAvailable).ToList();
        if (usable.Count == 0)
        {
            return results.FirstOrDefault() ?? ConversionOption.Unsupported(target, name, $"Already a {name}.");
        }

        var losses = new ConversionLosses();
        losses.AddRange(usable.SelectMany(r => r.Losses));
        int skipped = results.Count - usable.Count;
        if (skipped > 0)
        {
            losses.Add($"{skipped} of {results.Count} cards can't become a {name} and stay as they are.");
        }

        return new ConversionOption(target, name, losses.Any ? ConversionFidelity.Lossy : ConversionFidelity.Lossless, null, losses.ToList(), usable[0].Preview);
    }

    /// <summary>Plans converting the cards in place (same ids, so connection lines stay attached).</summary>
    public ConversionPlan PlanConvert(IReadOnlyList<CanvasItem> cards, CanvasItemType target)
    {
        ArgumentNullException.ThrowIfNull(cards);
        IElementContentAdapter? adapter = _registry.Find(target);
        if (adapter is null || adapter.TargetBlockReason is not null)
        {
            return ConversionPlan.Failed(adapter?.TargetBlockReason ?? "Unknown card type.");
        }

        var updates = new List<CardUpdate>();
        var warnings = new ConversionLosses();
        string? firstRefusal = null;
        foreach (CanvasItem card in cards.Where(c => c.ItemType != target))
        {
            if (WhyNotConvertible(card) is { } blocked)
            {
                firstRefusal ??= blocked;
                continue;
            }

            ElementContent content = ReadContent(card);
            ContentImportResult result = adapter.FromContent(content, CreateContext(card.Id));
            if (!result.IsAccepted)
            {
                firstRefusal ??= result.Rejection;
                continue;
            }

            warnings.AddRange(content.Omissions);
            warnings.AddRange(result.Losses);
            ConvertedCardData data = result.Data!;
            CanvasItemFields before = CanvasItemFields.From(card);
            (double w, double h) = SuggestSize(adapter, data);
            CanvasItemFields after = before with
            {
                ItemType = target,
                TextContent = data.TextContent,
                CodeLanguage = data.CodeLanguage ?? before.CodeLanguage,
                BulletMarkerStyle = data.BulletMarkerStyle ?? before.BulletMarkerStyle,
                Title = PickTitle(before.Title, data.SuggestedTitle),
                IsMinimal = target == CanvasItemType.Text && before.IsMinimal,
                Bounds = CanvasRect.Create(before.Bounds.X, before.Bounds.Y, Math.Max(before.Bounds.Width, w), Math.Max(before.Bounds.Height, h)),
                UpdatedAt = _clock.UtcNow
            };
            updates.Add(new CardUpdate(CanvasItemFields.Snapshot(card), after.ToCanvasItem()));
        }

        if (updates.Count == 0)
        {
            return ConversionPlan.Failed(firstRefusal ?? $"Already a {adapter.DisplayName}.");
        }

        int skipped = cards.Count(c => c.ItemType != target) - updates.Count;
        if (skipped > 0)
        {
            warnings.Add($"{skipped} card(s) can't become a {adapter.DisplayName} and stay as they are.");
        }

        var change = new CardGraphChange([], updates, [], [], []);
        string summary = updates.Count == 1 ? $"Convert to {adapter.DisplayName}" : $"Convert {updates.Count} cards to {adapter.DisplayName}";
        return new ConversionPlan(change, summary, warnings.ToList(), updates.Select(u => u.After.Id).ToList());
    }

    // ── Combine ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Targets for combining the cards into one, with fidelity, reason and preview.</summary>
    public IReadOnlyList<ConversionOption> GetCombineOptions(IReadOnlyList<CanvasItem> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return _registry.Targets.Select(t => EvaluateCombine(cards, t.Type)).ToList();
    }

    public ConversionOption EvaluateCombine(IReadOnlyList<CanvasItem> cards, CanvasItemType target)
    {
        ArgumentNullException.ThrowIfNull(cards);
        IElementContentAdapter? adapter = _registry.Find(target);
        string name = adapter?.DisplayName ?? target.ToString();
        if (adapter is null)
        {
            return ConversionOption.Unsupported(target, name, "Unknown card type.");
        }

        if (WhyNotCombinable(cards) is { } reason)
        {
            return ConversionOption.Unsupported(target, name, reason);
        }

        ElementContent content = BuildCombinedContent(Ordered(cards), adapter);
        return Evaluate(content, adapter, CreateContext());
    }

    /// <summary>Why the cards cannot be combined (fewer than two, a Secret, media or drawings among them); null when they can.</summary>
    public string? WhyNotCombinable(IReadOnlyList<CanvasItem> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count < 2)
        {
            return "Select two or more cards to combine.";
        }

        if (cards.Any(c => c.ItemType == CanvasItemType.Secret))
        {
            return "The selection includes a Secret: secrets are never merged into other cards.";
        }

        CanvasItem? blocked = cards.FirstOrDefault(c => WhyNotConvertible(c) is not null);
        return blocked is null ? null : $"\"{ContentText.Shorten(blocked.Title, 30)}\" can't be combined: {WhyNotConvertible(blocked)}";
    }

    /// <summary>
    /// Plans one new card of <paramref name="target"/> holding every card's content in reading order. Unless the originals
    /// are kept, they are removed and their connection lines move to the new card.
    /// </summary>
    public ConversionPlan PlanCombine(IReadOnlyList<CanvasItem> cards, CanvasItemType target, ConversionBoardContext board, CombineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(board);
        options ??= new CombineOptions();
        IElementContentAdapter? adapter = _registry.Find(target);
        if (adapter is null || adapter.TargetBlockReason is not null)
        {
            return ConversionPlan.Failed(adapter?.TargetBlockReason ?? "Unknown card type.");
        }

        if (WhyNotCombinable(cards) is { } reason)
        {
            return ConversionPlan.Failed(reason);
        }

        IReadOnlyList<CanvasItem> ordered = Ordered(cards);
        ElementContent content = BuildCombinedContent(ordered, adapter);
        ContentImportResult result = adapter.FromContent(content, CreateContext());
        if (!result.IsAccepted)
        {
            return ConversionPlan.Failed(result.Rejection!);
        }

        CanvasItem first = ordered[0];
        CanvasRect area = CardLayout.Union(ordered.Select(c => c.Bounds).ToList());
        (double w, double h) = SuggestSize(adapter, result.Data!);
        string title = ordered.Select(c => c.Title).Distinct(StringComparer.Ordinal).Count() == 1 && !IsGenericTitle(first.Title)
            ? first.Title
            : $"{adapter.DisplayName} ({ordered.Count} cards)";
        CanvasItem combined = NewCard(first, adapter, result.Data!, title, CanvasRect.Create(area.X, area.Y, w, h), board.NextZIndex);

        var warnings = new ConversionLosses();
        warnings.AddRange(result.Losses);
        IReadOnlyList<CanvasItem> removed = [];
        RepointPlan edges = new([], []);
        if (!options.KeepOriginals)
        {
            removed = ordered.Select(CanvasItemFields.Snapshot).ToList();
            edges = Repoint(board.Connections, ordered.Select(c => c.Id).ToList(), [combined.Id]);
        }

        var change = new CardGraphChange([combined], [], removed, edges.Added, edges.Removed);
        return new ConversionPlan(change, $"Combine {ordered.Count} cards into {adapter.DisplayName}", warnings.ToList(), [combined.Id]);
    }

    /// <summary>Lines of the replaced cards move to the replacement(s) (the shared re-pointing rules of every merge).</summary>
    private RepointPlan Repoint(IReadOnlyList<CanvasConnection> connections, IReadOnlyList<Guid> replacedIds, IReadOnlyList<Guid> replacementIds) =>
        ConnectionRepointer.Plan(connections, replacedIds.Distinct().ToDictionary(id => id, _ => replacementIds), _clock.UtcNow);

    // ── Split ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>How many pieces a split would make, and why it can't when it can't.</summary>
    public SplitPreview PreviewSplit(CanvasItem card, SplitMode mode)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (WhyNotConvertible(card) is { } blocked)
        {
            return new SplitPreview(0, [], blocked);
        }

        IReadOnlyList<ContentPiece> pieces = ContentSplitter.Split(ReadContent(card), mode);
        return pieces.Count < 2
            ? new SplitPreview(pieces.Count, pieces.Select(p => p.Title).ToList(), mode switch
            {
                SplitMode.Paragraphs => "The card has a single paragraph.",
                SplitMode.Items => "The card has a single top-level item.",
                _ => "The card has a single line."
            })
            : new SplitPreview(pieces.Count, pieces.Select(p => p.Title).ToList(), null);
    }

    /// <summary>Types every piece could become ("Each piece as ▸"): available when at least one piece converts.</summary>
    public IReadOnlyList<ConversionOption> GetSplitPieceOptions(CanvasItem card, SplitMode mode)
    {
        ArgumentNullException.ThrowIfNull(card);
        IReadOnlyList<ContentPiece> pieces = WhyNotConvertible(card) is null ? ContentSplitter.Split(ReadContent(card), mode) : [];
        var options = new List<ConversionOption>();
        foreach (IElementContentAdapter adapter in _registry.Targets)
        {
            if (pieces.Count < 2)
            {
                options.Add(ConversionOption.Unsupported(adapter.Type, adapter.DisplayName, "Nothing to split."));
                continue;
            }

            var evaluations = pieces.Select(p => Evaluate(PieceContentFor(p.Content, adapter.Type).Content, adapter, CreateContext())).ToList();
            int usable = evaluations.Count(e => e.IsAvailable);
            if (usable == 0)
            {
                options.Add(ConversionOption.Unsupported(adapter.Type, adapter.DisplayName, evaluations[0].Reason ?? "No piece fits."));
                continue;
            }

            var losses = new ConversionLosses();
            losses.AddRange(evaluations.SelectMany(e => e.Losses));
            if (usable < pieces.Count)
            {
                losses.Add($"{pieces.Count - usable} of {pieces.Count} pieces don't fit and become Notes.");
            }

            options.Add(new ConversionOption(adapter.Type, adapter.DisplayName, losses.Any ? ConversionFidelity.Lossy : ConversionFidelity.Lossless, null, losses.ToList(),
                string.Join('\n', evaluations.Where(e => e.IsAvailable).Take(4).Select(e => FirstLine(e.Preview)))));
        }

        return options;
    }

    /// <summary>
    /// Plans one new card per piece, laid out in columns beside the original and connected to it; when the original is
    /// not kept the pieces take its place and inherit its connection lines.
    /// </summary>
    public ConversionPlan PlanSplit(CanvasItem card, ConversionBoardContext board, SplitOptions options)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(options);
        SplitPreview preview = PreviewSplit(card, options.Mode);
        if (!preview.IsAvailable)
        {
            return ConversionPlan.Failed(preview.Reason ?? "Nothing to split.");
        }

        IReadOnlyList<ContentPiece> pieces = ContentSplitter.Split(ReadContent(card), options.Mode);
        var warnings = new ConversionLosses();
        var planned = new List<(CanvasItemFields Fields, IElementContentAdapter Adapter)>();
        int fallbacks = 0;
        foreach (ContentPiece piece in pieces)
        {
            CanvasItemType type = options.PieceType ?? AutoPieceType(piece.Content, card.ItemType);
            (ElementContent content, bool? task) = PieceContentFor(piece.Content, type);
            IElementContentAdapter adapter = _registry.Find(type) ?? _registry.Find(CanvasItemType.Text)!;
            ContentImportResult result = adapter.FromContent(content, CreateContext(card.Id));
            if (!result.IsAccepted)
            {
                fallbacks++;
                type = AutoPieceType(piece.Content, card.ItemType);
                (content, task) = PieceContentFor(piece.Content, type);
                adapter = _registry.Find(type)!;
                result = adapter.FromContent(content, CreateContext(card.Id));
                if (!result.IsAccepted)
                {
                    adapter = _registry.Find(CanvasItemType.Text)!;
                    result = adapter.FromContent(content, CreateContext(card.Id));
                }
            }

            warnings.AddRange(result.Losses);
            (double w, double h) = SuggestSize(adapter, result.Data!);
            CanvasItem pieceCard = NewCard(card, adapter, result.Data!, NewCardTitle(adapter, result.Data!, piece.Title), CanvasRect.Create(0, 0, w, h), board.NextZIndex + planned.Count);
            CanvasItemFields fields = CanvasItemFields.From(pieceCard) with
            {
                IsTask = task is not null,
                IsTaskDone = task == true
            };
            planned.Add((fields, adapter));
        }

        if (fallbacks > 0 && options.PieceType is { } wanted)
        {
            warnings.Add($"{fallbacks} piece(s) can't become a {DisplayName(wanted)} and were made {DisplayName(CanvasItemType.Text)}s instead.");
        }

        IReadOnlyList<CanvasRect> slots = CardLayout.BesideSource(card.Bounds, planned.Select(p => (p.Fields.Bounds.Width, p.Fields.Bounds.Height)).ToList(), replaceSource: !options.KeepSource);
        List<CanvasItem> added = planned.Select((p, i) => (p.Fields with { Bounds = slots[i] }).ToCanvasItem()).ToList();
        List<Guid> addedIds = added.Select(a => a.Id).ToList();

        var addedConnections = new List<CanvasConnection>();
        var removedConnections = new List<CanvasConnection>();
        IReadOnlyList<CanvasItem> removed = [];
        if (options.KeepSource)
        {
            if (options.ConnectToSource)
            {
                addedConnections.AddRange(added.Select(a => CanvasConnection.Create(card.BoardId, card.Id, a.Id, _clock.UtcNow)));
            }
        }
        else
        {
            removed = [CanvasItemFields.Snapshot(card)];
            RepointPlan edges = Repoint(board.Connections, [card.Id], addedIds);
            addedConnections.AddRange(edges.Added);
            removedConnections.AddRange(edges.Removed);
        }

        var change = new CardGraphChange(added, [], removed, addedConnections, removedConnections);
        return new ConversionPlan(change, $"Split into {added.Count} cards", warnings.ToList(), addedIds);
    }

    // ── Selected text ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Why selected text of this card can't become a new card; null when it can.</summary>
    public string? WhyNotSelectable(CanvasItem card, string? selectedText)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.ItemType == CanvasItemType.Secret)
        {
            return ConversionMessages.SecretRefused;
        }

        if (card.ItemType is not (CanvasItemType.Text or CanvasItemType.Code or CanvasItemType.Markdown or CanvasItemType.Callout))
        {
            return "Select lines inside a note or code card.";
        }

        return string.IsNullOrWhiteSpace(selectedText) ? "Select some text first." : null;
    }

    /// <summary>Targets for the selected text, with fidelity, reason and preview.</summary>
    public IReadOnlyList<ConversionOption> GetSelectionOptions(CanvasItem card, string? selectedText)
    {
        ArgumentNullException.ThrowIfNull(card);
        string? reason = WhyNotSelectable(card, selectedText);
        ElementContent? content = reason is null ? SelectionContent(card, selectedText!) : null;
        return _registry.Targets
            .Select(t => content is null ? ConversionOption.Unsupported(t.Type, t.DisplayName, reason!) : Evaluate(content, t, CreateContext(card.Id)))
            .ToList();
    }

    /// <summary>
    /// Plans a new card of <paramref name="target"/> from the selected range, placed beside the card. Optionally removes
    /// the text from the card, leaving a "↗ title" pointer line and a connection to the new card.
    /// </summary>
    public ConversionPlan PlanSelection(
        CanvasItem card,
        int selectionStart,
        int selectionLength,
        CanvasItemType target,
        ConversionBoardContext board,
        SelectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(board);
        options ??= new SelectionOptions();
        string text = card.TextContent ?? string.Empty;
        int start = Math.Clamp(selectionStart, 0, text.Length);
        int length = Math.Clamp(selectionLength, 0, text.Length - start);
        string selected = text.Substring(start, length);
        if (WhyNotSelectable(card, selected) is { } reason)
        {
            return ConversionPlan.Failed(reason);
        }

        IElementContentAdapter? adapter = _registry.Find(target);
        if (adapter is null || adapter.TargetBlockReason is not null)
        {
            return ConversionPlan.Failed(adapter?.TargetBlockReason ?? "Unknown card type.");
        }

        ElementContent selectedContent = SelectionContent(card, selected);
        ContentImportResult result = adapter.FromContent(selectedContent, CreateContext(card.Id));
        if (!result.IsAccepted)
        {
            return ConversionPlan.Failed(result.Rejection!);
        }

        (double w, double h) = SuggestSize(adapter, result.Data!);
        string title = NewCardTitle(adapter, result.Data!, ContentText.Shorten(ContentShaping.ToOutline(selectedContent).FirstOrDefault()?.Text ?? selected, 48));
        CanvasRect slot = CardLayout.BesideSource(card.Bounds, [(w, h)])[0];
        CanvasItem created = NewCard(card, adapter, result.Data!, title, slot, board.NextZIndex);

        var updates = new List<CardUpdate>();
        if (options.MoveOutOfSource)
        {
            string pointer = options.LeaveLink ? $"↗ {created.Title}" : string.Empty;
            string remaining = text.Remove(start, length).Insert(start, pointer);
            CanvasItemFields after = CanvasItemFields.From(card) with { TextContent = remaining, UpdatedAt = _clock.UtcNow };
            updates.Add(new CardUpdate(CanvasItemFields.Snapshot(card), after.ToCanvasItem()));
        }

        List<CanvasConnection> connections = options.LeaveLink
            ? [CanvasConnection.Create(card.BoardId, card.Id, created.Id, _clock.UtcNow)]
            : [];
        var change = new CardGraphChange([created], updates, [], connections, []);
        return new ConversionPlan(change, $"Selected text to {adapter.DisplayName}", result.Losses, [created.Id]);
    }

    // ── Shared steps ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>True for default titles ("Note", "Untitled", a type name) that a better suggested title may replace.</summary>
    public bool IsGenericTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) || GenericTitles.Contains(title.Trim()) ||
        _registry.Adapters.Any(a => string.Equals(a.DisplayName, title.Trim(), StringComparison.OrdinalIgnoreCase));

    private ConversionOption EvaluateOne(CanvasItem card, IElementContentAdapter adapter)
    {
        if (WhyNotConvertible(card) is { } blocked)
        {
            return ConversionOption.Unsupported(adapter.Type, adapter.DisplayName, blocked);
        }

        return Evaluate(ReadContent(card), adapter, CreateContext(card.Id));
    }

    private ConversionOption Evaluate(ElementContent content, IElementContentAdapter adapter, ElementConversionContext context)
    {
        if (content.IsSensitive)
        {
            return ConversionOption.Unsupported(adapter.Type, adapter.DisplayName, ConversionMessages.SecretRefused);
        }

        if (adapter.TargetBlockReason is { } blocked)
        {
            return ConversionOption.Unsupported(adapter.Type, adapter.DisplayName, blocked);
        }

        ContentImportResult result = adapter.FromContent(content, context);
        if (!result.IsAccepted)
        {
            return ConversionOption.Unsupported(adapter.Type, adapter.DisplayName, result.Rejection ?? "Not possible.");
        }

        var losses = new ConversionLosses();
        losses.AddRange(content.Omissions);
        losses.AddRange(result.Losses);
        return new ConversionOption(
            adapter.Type,
            adapter.DisplayName,
            losses.Any ? ConversionFidelity.Lossy : ConversionFidelity.Lossless,
            null,
            losses.ToList(),
            Preview(adapter, result.Data!, context));
    }

    /// <summary>The first lines of what the converted card will show, as plain text.</summary>
    public string Preview(IElementContentAdapter adapter, ConvertedCardData data, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(data);
        if (adapter.Type == CanvasItemType.Secret)
        {
            return $"{data.SuggestedTitle ?? SecretElementCore.DefaultLabel}: {SecretElementCore.Mask} (encrypted)";
        }

        CanvasItem probe = CanvasItem.Create(Guid.NewGuid(), adapter.Type, data.SuggestedTitle ?? adapter.DisplayName, CanvasRect.Create(0, 0, 10, 10),
            StorageMode.Inline, _clock.UtcNow, textContent: data.TextContent, codeLanguage: data.CodeLanguage, bulletMarkerStyle: data.BulletMarkerStyle);
        string plain = ContentTextWriter.WritePlain(adapter.ToContent(probe, context));
        string[] lines = ContentText.Lines(plain).Where(l => l.Length > 0).ToArray();
        string head = string.Join('\n', lines.Take(PreviewLines));
        if (head.Length > PreviewChars)
        {
            head = head[..PreviewChars].TrimEnd() + "…";
        }
        else if (lines.Length > PreviewLines)
        {
            head += $"\n… {lines.Length - PreviewLines} more line(s)";
        }

        return head;
    }

    private IReadOnlyList<CanvasItem> Ordered(IReadOnlyList<CanvasItem> cards)
    {
        IReadOnlyList<int> order = CardLayout.ReadingOrder(cards.Select(c => c.Bounds).ToList());
        return order.Select(i => cards[i]).ToList();
    }

    /// <summary>
    /// One content for several cards, shaped for the target: text targets get a heading per card, table targets a row per
    /// card (or the tables stacked), list targets one row per card with its lines nested under it. A card that is a task
    /// becomes a ticked/unticked row.
    /// </summary>
    private ElementContent BuildCombinedContent(IReadOnlyList<CanvasItem> cards, IElementContentAdapter adapter)
    {
        var contents = cards.Select(c => (Card: c, Content: ReadContent(c))).ToList();
        var blocks = new List<ContentBlock>();
        switch (adapter.Shape)
        {
            case ContentShape.Text:
                for (int i = 0; i < contents.Count; i++)
                {
                    (CanvasItem card, ElementContent content) = contents[i];
                    string heading = IsGenericTitle(card.Title) ? $"{DisplayName(card.ItemType)} {i + 1}" : card.Title;
                    blocks.Add(new HeadingBlock(heading, 2));
                    blocks.AddRange(content.Blocks);
                }

                break;

            case ContentShape.Table when contents.All(c => c.Content.Blocks.Count > 0 && c.Content.Blocks.All(b => b is TableRowBlock)):
                TableRowBlock? header = null;
                foreach ((_, ElementContent content) in contents)
                {
                    foreach (TableRowBlock row in content.Blocks.Cast<TableRowBlock>())
                    {
                        if (row.IsHeader && header is null && blocks.Count == 0)
                        {
                            header = row;
                            blocks.Add(row);
                        }
                        else if (!(row.IsHeader && header is not null && row.Equals(header)))
                        {
                            blocks.Add(row with { IsHeader = false });
                        }
                    }
                }

                break;

            case ContentShape.Table:
                bool titled = contents.Any(c => !IsGenericTitle(c.Card.Title));
                foreach ((CanvasItem card, ElementContent content) in contents)
                {
                    string text = string.Join("; ", ContentShaping.ToOutline(content).Select(o => o.Text));
                    blocks.Add(new TableRowBlock(titled ? [card.Title, text] : [text]));
                }

                break;

            default:
                foreach ((CanvasItem card, ElementContent content) in contents)
                {
                    IReadOnlyList<OutlineItem> rows = ContentShaping.ToOutline(content);
                    bool? cardTask = card.IsTask ? card.IsTaskDone : null;
                    if (rows.Count <= 1)
                    {
                        string text = rows.Count == 1 ? rows[0].Text : card.Title;
                        if (rows.Count == 1 && content.Blocks.Count == 1 && content.Blocks[0] is LinkBlock link)
                        {
                            blocks.Add(new ListItemBlock(ContentTextWriter.WriteLink(link with { Title = IsGenericTitle(card.Title) ? link.Title : card.Title })));
                            continue;
                        }

                        blocks.Add(new ListItemBlock(text, 0, cardTask ?? (rows.Count == 1 ? rows[0].Checked : null)));
                        continue;
                    }

                    bool useTitle = !IsGenericTitle(card.Title);
                    blocks.Add(new ListItemBlock(useTitle ? card.Title : rows[0].Text, 0, cardTask));
                    foreach (OutlineItem row in rows.Skip(useTitle ? 0 : 1))
                    {
                        blocks.Add(new ListItemBlock(row.Text, row.Level + 1, row.Checked, row.Marker));
                    }
                }

                break;
        }

        return new ElementContent(blocks);
    }

    /// <summary>The type a piece becomes when the user did not choose one.</summary>
    private static CanvasItemType AutoPieceType(ElementContent piece, CanvasItemType sourceType)
    {
        if (piece.Blocks.Count == 1)
        {
            return piece.Blocks[0] switch
            {
                LinkBlock => CanvasItemType.Link,
                CodeBlock code when !CodeLanguageDetector.IsPlain(code.Language) => CanvasItemType.Code,
                _ => CanvasItemType.Text
            };
        }

        bool outline = piece.Blocks.All(b => b is ListItemBlock);
        return outline && sourceType is CanvasItemType.BulletList or CanvasItemType.TreeView or CanvasItemType.TaskList
            ? sourceType
            : outline && sourceType == CanvasItemType.Text ? CanvasItemType.BulletList : CanvasItemType.Text;
    }

    /// <summary>
    /// A single ticked/unticked row becomes card-level task state for targets without checkboxes (the piece card is
    /// marked as a task, done when the row was ticked).
    /// </summary>
    private static (ElementContent Content, bool? Task) PieceContentFor(ElementContent piece, CanvasItemType target)
    {
        if (piece.Blocks.Count == 1 && piece.Blocks[0] is ListItemBlock { Checked: bool done } item &&
            target is not (CanvasItemType.TaskList or CanvasItemType.Reminder or CanvasItemType.Table or CanvasItemType.DataViewer))
        {
            return (piece.WithBlocks([TextLineBlock(item.Text)]), done);
        }

        return (piece, null);
    }

    private static ContentBlock TextLineBlock(string text) =>
        ContentTextParser.TryParseLinkLine(text, out LinkBlock? link) ? link : new ParagraphBlock(text);

    private ElementContent SelectionContent(CanvasItem card, string selected)
    {
        IElementContentAdapter adapter = _registry.Find(card.ItemType)!;
        CanvasItem probe = (CanvasItemFields.From(card) with { TextContent = selected }).ToCanvasItem();
        return adapter.ToContent(probe, CreateContext(card.Id));
    }

    private CanvasItem NewCard(CanvasItem styleSource, IElementContentAdapter adapter, ConvertedCardData data, string title, CanvasRect bounds, int zIndex)
    {
        DateTimeOffset now = _clock.UtcNow;
        CanvasItemFields fields = CanvasItemFields.From(styleSource) with
        {
            Id = Guid.NewGuid(),
            ItemType = adapter.Type,
            Title = string.IsNullOrWhiteSpace(title) ? adapter.DisplayName : ElementText.OneLine(title),
            TextContent = data.TextContent,
            StorageMode = StorageMode.Inline,
            FilePath = null,
            OriginalFileName = null,
            MimeType = null,
            FileSizeBytes = null,
            DurationMs = null,
            Bounds = bounds,
            ZIndex = zIndex,
            IsMinimal = false,
            IsCollapsed = false,
            IsTask = false,
            IsTaskDone = false,
            CodeLanguage = data.CodeLanguage,
            ShowCodeLineNumbers = null,
            BulletMarkerStyle = data.BulletMarkerStyle,
            CreatedAt = now,
            UpdatedAt = now
        };
        return fields.ToCanvasItem();
    }

    private (double Width, double Height) SuggestSize(IElementContentAdapter adapter, ConvertedCardData data)
    {
        (double width, double height) = adapter.DefaultSize;
        if (!adapter.GrowsWithRows && adapter.Type != CanvasItemType.Text)
        {
            return (width, height);
        }

        int rows = ContentText.Lines(data.TextContent).Count(l => !string.IsNullOrWhiteSpace(l));
        if (adapter.Type == CanvasItemType.Table)
        {
            rows = TableElementCore.Load(data.TextContent).RowCount;
        }

        double grown = 64 + (rows * (adapter.Type == CanvasItemType.Text ? 20 : 28));
        return (width, Math.Clamp(grown, height, 640));
    }

    /// <summary>
    /// Title of a new card made from a piece of another card: the piece's own first line, except for links (page title or
    /// host) and secrets (the label — a secret's title must never be its value).
    /// </summary>
    private static string NewCardTitle(IElementContentAdapter adapter, ConvertedCardData data, string pieceTitle) =>
        adapter.Type is CanvasItemType.Secret or CanvasItemType.Link
            ? data.SuggestedTitle ?? (adapter.Type == CanvasItemType.Secret ? SecretElementCore.DefaultLabel : pieceTitle)
            : pieceTitle;

    private string PickTitle(string current, string? suggested) =>
        IsGenericTitle(current) && !string.IsNullOrWhiteSpace(suggested) ? ElementText.OneLine(suggested) : current;

    private static string FirstLine(string text) => ContentText.Lines(text).FirstOrDefault(l => l.Length > 0) ?? string.Empty;
}
