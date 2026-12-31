using System.Text.Json.Nodes;
using Maswadda.Application.Calendar;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Sharing;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.AppExport;

/// <summary>A card the dialog names, with why it stays or what of it goes.</summary>
public sealed record ExportNote(string Card, string Why);

/// <summary>A file that goes along. <see cref="Target"/> is its place in the vault of the exported app.</summary>
public sealed record ExportFile(string Source, string Target, long Bytes);

/// <summary>
/// One pad, or a pad with one card, as it goes into an exported app: new objects made field by field from what is allowed, never a
/// copy of what is stored. Texts are cleaned by <see cref="ExportText"/>, and every card first by <see cref="SharedCards"/>,
/// which already decides what may leave this PC when a pad is shared.
/// </summary>
public sealed record ExportedPad(
    Board Board, IReadOnlyList<CanvasItem> Cards, IReadOnlyList<CanvasConnection> Lines, IReadOnlyList<PadVariable> Variables,
    IReadOnlyList<ExportFile> Files, IReadOnlyList<ExportNote> LeftOut, IReadOnlyList<ExportNote> WithLess, IReadOnlyList<string> SecretVariables, int Gaps)
{
    public const string BackgroundFolder = "_backgrounds";

    /// <summary>Databases, logs and backups stay, also as the file of a card.</summary>
    private static readonly HashSet<string> KeptFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".db", ".db3", ".sqlite", ".sqlite3", ".mdf", ".ldf", ".ndf", ".bak", ".log"
    };

    /// <param name="pad">As it is stored.</param>
    /// <param name="card">Only this card of it, with its cards when it is a panel, or null for all.</param>
    /// <param name="text">Cleans the texts; its gaps are counted.</param>
    /// <param name="findVariable">The variable a card of the pad gets for a name.</param>
    /// <param name="findFile">The full path and size of a stored file, or null when it is not there.</param>
    /// <param name="findBackground">The full path of the pad's own background picture.</param>
    public static ExportedPad Of(
        BoardSnapshot pad, Guid? card, ExportText text, Func<string, PadVariable?> findVariable, Func<string, (string Path, long Bytes)?> findFile,
        Func<string, string?> findBackground, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pad);
        ArgumentNullException.ThrowIfNull(text);
        Guid board = Guid.NewGuid();
        List<CanvasItem> wanted = [.. pad.Items.Where(i => card is null || i.Id == card || PanelRules.PanelOf(i) == card).Select(LegacyElementMigration.Migrate)];
        HashSet<Guid> onPad = [.. wanted.Where(i => ExportRules.Goes(i.ItemType)).Select(i => i.Id)];
        List<CanvasItem> cards = [];
        List<ExportFile> files = [];
        List<ExportNote> leftOut = [];
        List<ExportNote> withLess = [];
        foreach (CanvasItem item in wanted)
        {
            ct.ThrowIfCancellationRequested();
            if (ExportRules.WhyNot(item.ItemType) is { } why)
            {
                leftOut.Add(new ExportNote(item.Title, why));
                continue;
            }

            ExportFile? file = null;
            if (SharedCards.HasFile(item.ItemType) || item.ItemType == CanvasItemType.VideoSticker)
            {
                (file, why) = FileOf(item, board, findFile);
                if (why is not null)
                {
                    leftOut.Add(new ExportNote(item.Title, why));
                    continue;
                }
            }

            string? address = item.ItemType switch
            {
                CanvasItemType.Repository => RepositoryElementCore.Load(item.TextContent).Data.Address,
                CanvasItemType.Project => ProjectElementCore.Load(item.TextContent).Data.Address,
                _ => null
            };
            if (address is not null && text.Clean(address) != address)
            {
                leftOut.Add(new ExportNote(item.Title, "its address holds your name"));
                continue;
            }

            if (CardOf(item, board, onPad, file, text, now) is not { } exported)
            {
                leftOut.Add(new ExportNote(item.Title, "it is too large or cannot be read"));
                continue;
            }

            cards.Add(exported);
            if (file is not null)
            {
                files.Add(file);
            }

            if (ExportRules.WhatGoes(item.ItemType) is { } less)
            {
                withLess.Add(new ExportNote(item.Title, less));
            }
        }

        HashSet<Guid> there = [.. cards.Select(c => c.Id)];
        List<CanvasConnection> lines = [.. pad.Connections.Where(l => there.Contains(l.SourceItemId) && there.Contains(l.TargetItemId)).Select(SharedCards.From)
            .Where(l => l.From != Guid.Empty)
            .Select(l => CanvasConnection.Rehydrate(l.Id, board, l.From, l.To, l.Label is null ? null : text.Clean(l.Label), (ConnectionStyle)l.Style, now))];

        (List<PadVariable> variables, List<string> secrets) = VariablesOf(cards, lines, board, text, findVariable);
        Board made = BoardOf(pad.Board, board, card is null ? null : cards.FirstOrDefault(c => c.Id == card)?.Title ?? "Card", files, text, findBackground, now);
        return new ExportedPad(made, cards, lines, variables, files, leftOut, withLess, secrets, text.Gaps);
    }

    private static Board BoardOf(Board pad, Guid id, string? cardTitle, List<ExportFile> files, ExportText text, Func<string, string?> findBackground, DateTimeOffset now)
    {
        string? background = null;
        if (cardTitle is null)
        {
            background = SharedBackground.Clean(pad.CanvasBackgroundStyle, out string? picture);
            if (background is not null && picture is not null && findBackground(picture) is { } path && new FileInfo(path) is { Exists: true } file)
            {
                files.Add(new ExportFile(path, $"{BackgroundFolder}/{file.Name}", file.Length));
                int start = background.IndexOf('{', StringComparison.Ordinal);
                JsonObject options = JsonNode.Parse(background[start..])!.AsObject();
                options["imageKey"] = picture; // a name made of the picture's content
                background = background[..start] + options.ToJsonString();
            }
        }

        return Board.Rehydrate(
            id, OutsideText.Clean(text.Clean(cardTitle ?? pad.Title), 200) is { Length: > 0 } title ? title : "Pad", cardTitle is null && pad.Description is { } about ? text.Clean(about) : null,
            pad.Viewport, pad.IsGridSnapEnabled, now, now, showCodeLineNumbers: pad.ShowCodeLineNumbers, canvasBackgroundStyle: background);
    }

    private static (ExportFile? File, string? WhyNot) FileOf(CanvasItem item, Guid board, Func<string, (string Path, long Bytes)?> findFile)
    {
        if (string.IsNullOrWhiteSpace(item.FilePath))
        {
            return (null, null); // no file was chosen yet
        }

        if (findFile(item.FilePath) is not { } found)
        {
            return (null, "its file is not there");
        }

        string extension = Path.GetExtension(found.Path);
        if (KeptFiles.Contains(extension))
        {
            return (null, "its file is a database, a log or a backup");
        }

        if (CredentialFileDetector.Detect(item.OriginalFileName ?? found.Path) is not null || CredentialFileDetector.Detect(found.Path) is not null)
        {
            return (null, "its file holds keys or passwords");
        }

        string type = extension.Length is > 1 and <= 12 && extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension.ToLowerInvariant() : ".bin";
        return (new ExportFile(found.Path, $"{board:D}/{Guid.NewGuid():N}{type}", found.Bytes), null);
    }

    private static CanvasItem? CardOf(CanvasItem item, Guid board, IReadOnlySet<Guid> onPad, ExportFile? file, ExportText text, DateTimeOffset now)
    {
        bool isOpen = SharedCards.IsOpen(item.ItemType);

        // Another type gets its place, look and title as an empty note, and its content after that.
        CanvasItem source = isOpen ? item : Filled(item, CanvasItemType.Text, null, item.Title, item.Metadata);
        SharedCard shared = SharedCards.From(source, onPad, null);
        if (SharedCards.TypeOf(shared) is null)
        {
            return null;
        }

        string? content = shared.Text;
        try
        {
            content = !isOpen ? ContentOf(item, text)
                : content is null ? null
                : SharedCards.DataNames(item.ItemType) is null ? text.Clean(content)
                : text.CleanJson(WithOwnView(item, content));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }

        CanvasItem made = SharedCards.ToItem(
            shared with
            {
                Title = shared.Title is null ? null : text.Clean(shared.Title),
                File = file is null ? null : new SharedFile("file", item.OriginalFileName is null ? null : text.Clean(Path.GetFileName(item.OriginalFileName)), file.Bytes)
            },
            item.Id, board, now, file?.Target);
        CanvasItemType type = item.ItemType == CanvasItemType.Chat ? CanvasItemType.Text : item.ItemType;
        string? metadata = made.Metadata;
        if (type == CanvasItemType.Link)
        {
            metadata = LinkViews.With(CardMetadata.Parse(metadata), LinkViews.Of(CardMetadata.Parse(item.Metadata))).ToJson();
        }

        return Filled(made, type, content, type == CanvasItemType.BoardPortal ? "Pad link" : made.Title, metadata);
    }

    /// <summary>What a guest may not see at once is the user's own here: whether a diagram is drawn and a timer rings.</summary>
    private static string WithOwnView(CanvasItem item, string content)
    {
        if (item.ItemType is not (CanvasItemType.Mermaid or CanvasItemType.Timer))
        {
            return content;
        }

        JsonObject data = JsonNode.Parse(content)!.AsObject();
        if (item.ItemType == CanvasItemType.Mermaid)
        {
            data["viewMode"] = MermaidElementCore.Load(item.TextContent).ViewMode.ToString();
        }
        else
        {
            data["playSound"] = JsonNode.Parse(item.TextContent!)?["playSound"]?.GetValue<bool>() ?? true;
        }

        return data.ToJsonString(ElementJson.Options);
    }

    /// <summary>The content of the types that a shared pad does not show.</summary>
    private static string? ContentOf(CanvasItem item, ExportText text)
    {
        switch (item.ItemType)
        {
            case CanvasItemType.Chat:
                return text.Clean(ChatElementCore.Load(item.TextContent).ToPlainText());

            case CanvasItemType.Repository:
                return new RepositoryElementCore(new RepositoryElementData { Address = RepositoryElementCore.Load(item.TextContent).Data.Address }).Save();

            case CanvasItemType.Project:
                return new ProjectElementCore(new ProjectElementData { Address = ProjectElementCore.Load(item.TextContent).Data.Address }).Save();

            case CanvasItemType.ApiRequest:
                ApiRequestElementCore request = ApiRequestElementCore.Load(item.TextContent); // which drops secret values
                request.Set(request.Data with
                {
                    Headers = [.. request.Data.Headers.Where(h => !h.Secret)],
                    User = string.Empty,
                    KeepAnswer = false,
                    AcceptLocalCertificate = false
                });
                return text.CleanJson(request.Save());

            case CanvasItemType.Deploy:
                return DeployElementCore.WithIisFolders(text.CleanJson(DeployElementCore.TextForExport(item.TextContent)), item.TextContent, text.FolderForOthers);

            case CanvasItemType.Calendar or CanvasItemType.Agenda:
                CalendarElementData calendar = CalendarElementCore.Load(item.TextContent).Data;
                return text.CleanJson(new CalendarElementCore(calendar with { ShowOutlook = false }).Save());

            case CanvasItemType.VideoSticker:
                GiphyElementData sticker = GiphyElementCore.Load(item.TextContent, Giphy.GiphyMediaKind.VideoSticker).Data;
                return text.CleanJson(new GiphyElementCore(new GiphyElementData
                {
                    Kind = sticker.Kind, Source = "shared", Title = sticker.Title, Width = sticker.Width, Height = sticker.Height, HasSound = sticker.HasSound, StartMuted = sticker.StartMuted
                }).Save());

            default:
                return null; // a pad link: the pad stays, and so does its name
        }
    }

    private static CanvasItem Filled(CanvasItem look, CanvasItemType type, string? content, string title, string? metadata) => CanvasItem.Rehydrate(
        look.Id, look.BoardId, type, title, content, look.StorageMode, look.FilePath, look.OriginalFileName, look.MimeType, look.FileSizeBytes, look.DurationMs, look.Bounds, look.ZIndex,
        look.AccentColor, look.CreatedAt, look.UpdatedAt, look.IsMinimal, look.TextAlignment, look.FontFamily, look.FontSize, look.IsBold, look.IsItalic, look.TextColor, look.BackgroundColor,
        look.IsCollapsed, look.IsTask, look.IsTaskDone, look.BorderColor, look.CodeLanguage, look.ShowCodeLineNumbers, look.BulletMarkerStyle, metadata);

    /// <summary>Only the variables that the exported cards use. A secret one does not go, so its name stays to be seen in the text.</summary>
    private static (List<PadVariable> Variables, List<string> Secrets) VariablesOf(
        IEnumerable<CanvasItem> cards, IEnumerable<CanvasConnection> lines, Guid board, ExportText text, Func<string, PadVariable?> find)
    {
        List<PadVariable> variables = [];
        List<string> secrets = [];
        IEnumerable<string?> texts = cards.SelectMany(c => new[] { c.Title, c.TextContent }).Concat(lines.Select(l => l.Label));
        foreach (string name in texts.SelectMany(StoredVariableText.Names).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (find(name) is not { } variable)
            {
                continue;
            }

            if (variable.IsSecret || ApiRequests.ApiRequestRules.IsSecretName(variable.Name))
            {
                secrets.Add(variable.Name);
            }
            else
            {
                variables.Add(new PadVariable { BoardId = board, Name = variable.Name, Stored = text.Clean(variable.Stored), IsQuickWord = variable.IsQuickWord });
            }
        }

        return (variables, secrets);
    }
}
