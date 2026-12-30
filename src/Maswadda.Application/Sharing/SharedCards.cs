using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.Calendar;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Sharing;

/// <summary>
/// What may leave the owner's computer, and what a guest's Maswadda takes in. It is an allow list: a card type, a field
/// of a card and a property of its data go only when they are named here. A type that is not named, so also every new
/// one, is a placeholder. <see cref="Clean"/> runs on both sides, because neither trusts the other.
/// </summary>
public static partial class SharedCards
{
    public const int MaxCardBytes = 1024 * 1024;
    public const int MaxFileBytes = 20 * 1024 * 1024;
    public const string HiddenText = "Hidden by the owner";

    /// <summary>The only placeholder with a text: the names of the projects and how each one is.</summary>
    public const string DeployKind = "Deploy";

    private const int MaxDeployText = 4000;

    private const int MaxTitle = 300;
    private const int MaxText = MaxCardBytes;
    private const double MaxCoordinate = 10_000_000;
    private const double MaxSide = 50_000;

    /// <summary>Cards whose text is plain text.</summary>
    private static readonly FrozenSet<CanvasItemType> PlainText = new[]
    {
        CanvasItemType.Text, CanvasItemType.Code, CanvasItemType.Calc, CanvasItemType.Link, CanvasItemType.BulletList, CanvasItemType.TreeView, CanvasItemType.TaskList,
        CanvasItemType.Image, CanvasItemType.Audio, CanvasItemType.Video, CanvasItemType.Pdf, CanvasItemType.File
    }.ToFrozenSet();

    /// <summary>Cards that keep JSON, with the properties that go. Ids of other cards, web addresses of media and search phrases do not.</summary>
    private static readonly FrozenDictionary<CanvasItemType, FrozenSet<string>> Data = new Dictionary<CanvasItemType, string>
    {
        [CanvasItemType.Table] = "hasHeaderRow cells",
        [CanvasItemType.Frame] = "description fillColor", // these three only come from an older Maswadda
        [CanvasItemType.Ink] = "strokes color thickness isHighlighter points tool penColor penThickness highlighterColor highlighterThickness",
        [CanvasItemType.Mermaid] = "source",
        [CanvasItemType.Latex] = "source isDisplayMode fontSize",
        [CanvasItemType.Timer] = "mode focusSeconds breakSeconds countdownSeconds phase status endsAtUtc remainingMs runStartedAtUtc elapsedMs completedFocusSessions lastFinishedAtUtc",
        [CanvasItemType.Reminder] = "text dueAtUtc status snoozedUntilUtc firedAtUtc doneAtUtc repeat durationMinutes isAllDay place",
        [CanvasItemType.DataViewer] = "source format filter collapsedPaths showSource",
        [CanvasItemType.TextDiff] = "left right leftLabel rightLabel mode ignoreWhitespace ignoreCase",
        [CanvasItemType.ColorPalette] = "swatches id hex name contrastForegroundId contrastBackgroundId",
        [CanvasItemType.FlowShape] = "shape text",
        [CanvasItemType.DecisionMatrix] = "criteria options id name weight scores maxScore",
        [CanvasItemType.ExplainError] = "errorText answer isStopped inArabic", // not the model: its path is of the owner's PC
        [CanvasItemType.Assumptions] = "items text note state",
        [CanvasItemType.Steps] = "steps text note mode current",
        [CanvasItemType.Phases] = "phases id text tasks done start end current view",
        [CanvasItemType.Panel] = "arrange", // which cards are in it, the cards say
        [CanvasItemType.Counter] = "mode value step resetValue target unit",
        [CanvasItemType.QrCode] = "content errorCorrection sizePx quietZone darkColor lightColor",
        [CanvasItemType.Contact] = "name role company phone email website notes",
        [CanvasItemType.Gif] = "kind source title width height",
        [CanvasItemType.Sticker] = "kind title width height"
    }.ToFrozenDictionary(p => p.Key, p => p.Value.Split(' ').ToFrozenSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>Cards that name something on the owner's computer or an account. Their title and kind go, nothing else.</summary>
    private static readonly FrozenDictionary<CanvasItemType, string> OnlyTitle = new Dictionary<CanvasItemType, string>
    {
        [CanvasItemType.AppShortcut] = "App",
        [CanvasItemType.FolderShortcut] = "Folder",
        [CanvasItemType.Database] = "Database",
        [CanvasItemType.ApiRequest] = "API request",
        [CanvasItemType.RequestChain] = "Request chain",
        [CanvasItemType.McpTool] = "MCP tool",
        [CanvasItemType.Repository] = "Repository",
        [CanvasItemType.Project] = "Project",
        [CanvasItemType.Environment] = "Environment",
        [CanvasItemType.Mail] = "Mail",
        [CanvasItemType.Chat] = "Chat",
        [CanvasItemType.ClipboardShelf] = "Clipboard shelf",
        [CanvasItemType.Command] = "Command",
        [CanvasItemType.TodoFinder] = "TODO finder",
        [CanvasItemType.LoadTest] = "Load test",
        [CanvasItemType.Event] = "Event",
        [CanvasItemType.Hook] = "Hook",
        [CanvasItemType.Deploy] = DeployKind,
        [CanvasItemType.AgenticCode] = "Agentic code",
        [CanvasItemType.Calendar] = "Calendar",
        [CanvasItemType.Agenda] = "Agenda",
        [CanvasItemType.VideoSticker] = "Video sticker",
        [CanvasItemType.Ruler] = "Ruler",
        [CanvasItemType.ScreenGif] = "Screen to GIF"
    }.ToFrozenDictionary();

    /// <summary>Cards of which not even the title goes: it can name a secret or another pad.</summary>
    private static readonly FrozenDictionary<CanvasItemType, string> OnlyKind = new Dictionary<CanvasItemType, string>
    {
        [CanvasItemType.Secret] = "Secret",
        [CanvasItemType.Account] = "Account",
        [CanvasItemType.Terminal] = "Terminal",
        [CanvasItemType.TestServer] = "Test Server",
        [CanvasItemType.Ssh] = "SSH",
        [CanvasItemType.TeamsChat] = "Teams Chat",
        [CanvasItemType.BoardPortal] = "Pad portal"
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, string> PictureTypes = new Dictionary<string, string>
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".bmp"] = "image/bmp", [".webp"] = "image/webp"
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static bool HasFile(CanvasItemType type) => ShowsPicture(type) || type is CanvasItemType.Audio or CanvasItemType.Video or CanvasItemType.Pdf or CanvasItemType.File;

    /// <summary>A card that is a picture: guests need its file to see it, so it goes without the right to copy.</summary>
    public static bool ShowsPicture(CanvasItemType type) => type is CanvasItemType.Image or CanvasItemType.Gif or CanvasItemType.Sticker;

    /// <summary>A type whose content goes; of the others only a placeholder does.</summary>
    internal static bool IsOpen(CanvasItemType type) => PlainText.Contains(type) || Data.ContainsKey(type);

    public static CanvasItemType? TypeOf(SharedCard card) =>
        Enum.TryParse(card.Kind, out CanvasItemType type) && type.ToString() == card.Kind && IsOpen(type) ? type : null;

    /// <summary>The properties that go of a card that keeps JSON; null for plain text and for placeholders.</summary>
    internal static IReadOnlySet<string>? DataNames(CanvasItemType type) => Data.GetValueOrDefault(type);

    /// <summary>The owner's card as guests may have it. <paramref name="onPad"/> are the ids of the pad's cards.</summary>
    public static SharedCard From(CanvasItem item, IReadOnlySet<Guid> onPad, SharedFile? file)
    {
        ArgumentNullException.ThrowIfNull(item);
        CardMetadata metadata = CardMetadata.Parse(item.Metadata);
        bool open = IsOpen(item.ItemType);
        var card = new SharedCard
        {
            Id = item.Id,
            In = CardGraph.PanelRules.PanelOf(item),
            Kind = open ? item.ItemType.ToString() : SharedCard.Hidden,
            Of = open ? null : OnlyTitle.GetValueOrDefault(item.ItemType) ?? OnlyKind.GetValueOrDefault(item.ItemType) ?? "Card",
            Title = open || OnlyTitle.ContainsKey(item.ItemType) ? item.Title : null,
            Text = open ? item.TextContent : item.ItemType == CanvasItemType.Deploy ? DeployText(item) : null,
            X = item.Bounds.X,
            Y = item.Bounds.Y,
            W = item.Bounds.Width,
            H = item.Bounds.Height,
            Z = item.ZIndex,
            Accent = item.AccentColor,
            Color = item.TextColor,
            Back = item.BackgroundColor,
            Border = item.BorderColor,
            Font = item.FontFamily,
            FontSize = item.FontSize,
            Bold = item.IsBold,
            Italic = item.IsItalic,
            Align = (int)item.TextAlignment,
            Minimal = item.IsMinimal,
            Folded = item.IsCollapsed,
            Task = item.IsTask,
            Done = item.IsTaskDone,
            Due = metadata.GetText(TaskDue.MetadataName),
            Language = open ? item.CodeLanguage : null,
            LineNumbers = item.ShowCodeLineNumbers,
            Marker = item.BulletMarkerStyle,
            Frame = metadata.Frame,
            Fit = metadata.GetText(MediaFits.MetadataName),
            Direction = metadata.Direction,
            Reactions = open && !metadata.ReactionsHidden ? [.. metadata.Reactions.Select(r => new SharedReaction(r.Emoji, r.Count))] : null,
            Milliseconds = item.DurationMs,
            File = open && HasFile(item.ItemType) ? file : null
        };
        return Clean(card, onPad) ?? new SharedCard { Id = item.Id, Of = "Card", W = CanvasRect.MinWidth, H = CanvasRect.MinHeight };
    }

    /// <summary>
    /// The card with only allowed kinds, sizes and characters, or null when it is no card at all. Cleaning twice changes
    /// nothing more.
    /// </summary>
    public static SharedCard? Clean(SharedCard? card, IReadOnlySet<Guid>? onPad = null)
    {
        if (card is null || card.Id == Guid.Empty || !IsPlace(card.X) || !IsPlace(card.Y) || !IsPlace(card.W) || !IsPlace(card.H))
        {
            return null;
        }

        CanvasItemType? type = TypeOf(card);
        string? text = type is { } known ? CleanText(known, card.Text, onPad) : card.Of == DeployKind ? CleanDeployText(card.Text) : null;
        bool lost = type is not null && text is null && !string.IsNullOrWhiteSpace(card.Text);
        if (lost)
        {
            type = null;
        }

        return new SharedCard
        {
            Id = card.Id,
            In = card.In is { } panel && panel != Guid.Empty && panel != card.Id && type != CanvasItemType.Panel && onPad?.Contains(panel) != false ? panel : null,
            V = Math.Max(0, card.V),
            Kind = type?.ToString() ?? SharedCard.Hidden,
            Of = type is null ? NullIfEmpty(OutsideText.Clean(lost ? card.Kind : card.Of, 40)) ?? "Card" : null,
            Title = NullIfEmpty(CleanTitle(card.Title, hidden: type is null)),
            Text = text,
            X = card.X,
            Y = card.Y,
            W = Math.Clamp(card.W, CanvasRect.MinWidth, MaxSide),
            H = Math.Clamp(card.H, CanvasRect.MinHeight, MaxSide),
            Z = Math.Clamp(card.Z, -1_000_000, 1_000_000),
            Accent = Color(card.Accent),
            Color = Color(card.Color),
            Back = Color(card.Back),
            Border = Color(card.Border),
            Font = card.Font is { Length: <= 60 } font && FontName().IsMatch(font) ? font : null,
            FontSize = card.FontSize is >= 4 and <= 400 ? card.FontSize : null,
            Bold = card.Bold,
            Italic = card.Italic,
            Align = Enum.IsDefined((ItemTextAlignment)card.Align) ? card.Align : 0,
            Minimal = card.Minimal,
            Folded = card.Folded,
            Task = card.Task,
            Done = card.Done,
            Due = TaskDue.Of(CardMetadata.Empty.WithText(TaskDue.MetadataName, card.Due)) is { } due ? TaskDue.Format(due) : null,
            Language = Word(card.Language),
            LineNumbers = card.LineNumbers,
            Marker = Word(card.Marker),
            Frame = CardMetadata.ParseFrame(card.Frame) is { } frame ? CardMetadata.FrameName(frame) : null,
            Fit = MediaFits.Parse(card.Fit) is { } fit ? MediaFits.Name(fit) : null,
            Direction = card.Direction is CardMetadata.RightToLeft or CardMetadata.LeftToRight ? card.Direction : null,
            Reactions = CleanReactions(card.Reactions),
            Milliseconds = card.Milliseconds is >= 0 and <= 864_000_000 ? card.Milliseconds : null,
            File = type is { } withFile && HasFile(withFile) ? Clean(card.File) : null
        };
    }

    /// <summary>"Shop: Running", one project per line. No folder, address, account, version or log is in it.</summary>
    private static string? DeployText(CanvasItem item) =>
        NullIfEmpty(string.Join('\n', DeployElementCore.Load(item.TextContent).Data.Projects.Select(p => DeployStates.Of(p.Id) is { } state ? $"{p.Name}: {DeployStates.WordFor(state)}" : p.Name)));

    private static string? CleanDeployText(string? text) =>
        NullIfEmpty(string.Join('\n', (text is { Length: > MaxDeployText } ? text[..MaxDeployText] : text ?? string.Empty).Split('\n').Select(l => OutsideText.Clean(l, 150)).Where(l => l.Length > 0)));

    public static SharedFile? Clean(SharedFile? file) =>
        file is { Tag: { Length: > 0 and <= 64 } tag } && tag.All(char.IsAsciiLetterOrDigit)
            ? new SharedFile(tag, NullIfEmpty(FileName(file.Name)), file.Size is >= 0 ? file.Size : null)
            : null;

    public static SharedLine? Clean(SharedLine? line) =>
        line is null || line.Id == Guid.Empty || line.From == Guid.Empty || line.To == Guid.Empty || line.From == line.To
            ? null
            : line with
            {
                V = Math.Max(0, line.V),
                Label = NullIfEmpty(CleanTitle(line.Label, hidden: false)),
                Style = Enum.IsDefined((ConnectionStyle)line.Style) ? line.Style : 0
            };

    public static SharedLine From(CanvasConnection line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Clean(new SharedLine { Id = line.Id, From = line.SourceItemId, To = line.TargetItemId, Label = line.Label, Style = (int)line.Style })
            ?? new SharedLine { Id = line.Id };
    }

    public static string CleanName(string? name, string fallback) => NullIfEmpty(OutsideText.Clean(name, 40)) ?? fallback;

    public static SharedPadLook Clean(SharedPadLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        return new SharedPadLook
        {
            Title = CleanName(look.Title?.Length > MaxTitle ? look.Title[..MaxTitle] : look.Title, "Pad"),
            Background = SharedBackground.Clean(look.Background, out _),
            Picture = Clean(look.Picture)
        };
    }

    /// <summary>The media type of a picture that may be sent and shown, or null. Both the name and the first bytes must say so.</summary>
    public static string? PictureType(string? extension, ReadOnlySpan<byte> start)
    {
        string? type = extension is null ? null : PictureTypes.GetValueOrDefault(extension);
        return type is not null && PictureExtension(start) is not null ? type : null;
    }

    /// <summary>What the first bytes of a picture say it is.</summary>
    public static string? PictureExtension(ReadOnlySpan<byte> start) =>
        start is [0x89, (byte)'P', (byte)'N', (byte)'G', ..] ? ".png"
        : start is [0xFF, 0xD8, 0xFF, ..] ? ".jpg"
        : start.StartsWith("GIF8"u8) ? ".gif"
        : start.StartsWith("BM"u8) ? ".bmp"
        : start.Length >= 12 && start.StartsWith("RIFF"u8) && start[8..].StartsWith("WEBP"u8) ? ".webp"
        : null;

    /// <summary>A guest's own copy of a card, for its screen or, when the owner allows it, for its pad.</summary>
    public static CanvasItem ToItem(SharedCard card, Guid id, Guid boardId, DateTimeOffset now, string? storedFile)
    {
        ArgumentNullException.ThrowIfNull(card);
        CanvasItemType? type = TypeOf(card);
        CardMetadata metadata = new()
        {
            Reactions = [.. (card.Reactions ?? []).Select(r => new CardReaction(r.Emoji, r.Count))],
            Direction = card.Direction,
            Frame = card.Frame
        };
        if (type == CanvasItemType.Link)
        {
            // Somebody else chose the address: its page is loaded only when the user asks for it.
            metadata = LinkViews.With(metadata, LinkView.Summary);
        }

        metadata = CardGraph.PanelRules.With(metadata, card.In);
        return CanvasItem.Rehydrate(
            id,
            boardId,
            type ?? CanvasItemType.Text,
            (type is null ? (card.Title is null || card.Title == card.Of ? card.Of : $"{card.Of}: {card.Title}") : card.Title) ?? string.Empty,
            type is null ? card.Text ?? HiddenText : card.Text,
            storedFile is null ? StorageMode.Inline : StorageMode.VaultManaged,
            storedFile,
            card.File?.Name,
            null,
            card.File?.Size,
            card.Milliseconds,
            CanvasRect.Create(card.X, card.Y, card.W, card.H),
            card.Z,
            card.Accent,
            now,
            now,
            card.Minimal,
            (ItemTextAlignment)card.Align,
            card.Font,
            card.FontSize,
            card.Bold,
            card.Italic,
            card.Color,
            card.Back,
            card.Folded,
            card.Task,
            card.Done,
            card.Border,
            card.Language,
            card.LineNumbers,
            card.Marker,
            metadata.WithText(TaskDue.MetadataName, card.Due).WithText(MediaFits.MetadataName, card.Fit).ToJson());
    }

    private static string? CleanText(CanvasItemType type, string? text, IReadOnlySet<Guid>? onPad)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText)
        {
            return null;
        }

        if (!Data.TryGetValue(type, out FrozenSet<string>? names))
        {
            string plain = CleanString(text);
            return type != CanvasItemType.Link || HttpUrl.TryParse(plain, assumeHttps: true, out _) ? plain : null;
        }

        try
        {
            if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) is not JsonObject data)
            {
                return null;
            }

            JsonObject kept = Keep(data, names, onPad);
            if (type == CanvasItemType.Mermaid)
            {
                // A drawn diagram can load pictures from the web; its text cannot.
                kept["viewMode"] = "Source";
            }
            else if (type == CanvasItemType.Timer)
            {
                kept["playSound"] = false;
            }
            else if (type is CanvasItemType.Gif or CanvasItemType.Sticker)
            {
                kept["source"] = "shared";
            }

            return kept.ToJsonString(ElementJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonObject Keep(JsonObject data, FrozenSet<string> names, IReadOnlySet<Guid>? onPad)
    {
        var kept = new JsonObject();
        foreach ((string name, JsonNode? value) in data)
        {
            if (!names.Contains(name))
            {
                continue;
            }

            kept[name] = name.ToUpperInvariant() switch
            {
                // Its names are the ids of the criteria.
                "SCORES" when value is JsonObject scores => new JsonObject(scores
                    .Where(s => s.Key.Length <= 64 && s.Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && s.Value?.GetValueKind() == JsonValueKind.Number)
                    .Select(s => KeyValuePair.Create(s.Key, s.Value?.DeepClone()))),
                "COLLAPSEDCHILDIDS" => new JsonArray([.. (value as JsonArray ?? [])
                    .Where(v => v is JsonValue id && id.TryGetValue(out string? textId) && Guid.TryParse(textId, out Guid child) && onPad?.Contains(child) != false)
                    .Select(v => v!.DeepClone())]),
                _ => KeepValue(value, names, onPad)
            };
        }

        return kept;
    }

    private static JsonNode? KeepValue(JsonNode? value, FrozenSet<string> names, IReadOnlySet<Guid>? onPad) => value switch
    {
        JsonObject inner => Keep(inner, names, onPad),
        JsonArray list => new JsonArray([.. list.Select(v => KeepValue(v, names, onPad))]),
        JsonValue text when text.GetValueKind() == JsonValueKind.String => CleanString(text.GetValue<string>()),
        _ => value?.DeepClone()
    };

    /// <summary>Cleaned text in which links to other cards lead nowhere and web addresses carry no password.</summary>
    internal static string CleanString(string text)
    {
        // The start of the first line matters in lists and code; the cleaner trims it.
        string indent = text[..^text.TrimStart(' ', '\t').Length];
        string clean = OutsideText.Clean(text, MaxText, keepLines: true);
        clean = AddressLogin().Replace(CardAddress().Replace(clean, "#"), "$1");
        return clean.Length == 0 ? clean : (indent.Length <= 100 ? indent : string.Empty) + clean;
    }

    private static string CleanTitle(string? title, bool hidden)
    {
        string clean = AddressLogin().Replace(CardAddress().Replace(OutsideText.Clean(title, MaxTitle), "#"), "$1");
        if (hidden && clean.IndexOf('?', StringComparison.Ordinal) is > 0 and var query && clean.Contains("://", StringComparison.Ordinal))
        {
            clean = clean[..query];
        }

        return Path.IsPathFullyQualified(clean) && !clean.StartsWith("//", StringComparison.Ordinal) ? FileName(clean) : clean;
    }

    private static string FileName(string? name)
    {
        string clean = OutsideText.Clean(name, 1000).TrimEnd('\\', '/');
        clean = clean[(clean.LastIndexOfAny(['\\', '/', ':']) + 1)..];
        return clean.Length <= 120 ? clean : clean[^120..];
    }

    private static IReadOnlyList<SharedReaction>? CleanReactions(IReadOnlyList<SharedReaction>? reactions)
    {
        List<SharedReaction> clean = [.. (reactions ?? [])
            .Where(r => r is { Count: > 0, Emoji: not null })
            .Take(30)
            .Select(r => new SharedReaction(OutsideText.Clean(r.Emoji, 16), Math.Min(r.Count, 9999)))
            .Where(r => r.Emoji.Length > 0)];
        return clean.Count == 0 ? null : clean;
    }

    private static bool IsPlace(double value) => double.IsFinite(value) && Math.Abs(value) <= MaxCoordinate;

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    private static string? Color(string? color) => color is not null && ColorCode().IsMatch(color) ? color : null;

    private static string? Word(string? word) => word is not null && ShortWord().IsMatch(word) ? word : null;

    [GeneratedRegex(@"maswadda://[^\s)\]>""'|]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CardAddress();

    [GeneratedRegex(@"\b([a-z][a-z0-9+.\-]{0,20}://)[^\s/@?#]{1,500}@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressLogin();

    [GeneratedRegex(@"\A#[0-9A-Fa-f]{3,8}\z")]
    private static partial Regex ColorCode();

    /// <summary>A name only: a font family in WPF can also be the address of a file.</summary>
    [GeneratedRegex(@"\A[\p{L}0-9 ,\-]{1,60}\z")]
    private static partial Regex FontName();

    [GeneratedRegex(@"\A[A-Za-z0-9#+._\-]{1,30}\z")]
    private static partial Regex ShortWord();
}

/// <summary>A pad's stored background without its picture's key. The stored form belongs to the app's canvas layer.</summary>
public static class SharedBackground
{
    private const string SpecPrefix = "spec:";
    private const string BuiltIn = "builtin:";

    private static readonly FrozenSet<string> Options =
        new[] { "patternId", "fit", "opacity", "dim", "blur", "patternOverImage", "movesWithCanvas" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary><paramref name="pictureKey"/> is the key of the owner's own picture; one that comes with Maswadda stays in the result.</summary>
    public static string? Clean(string? stored, out string? pictureKey)
    {
        pictureKey = null;
        if (string.IsNullOrWhiteSpace(stored) || stored.Length > 2000)
        {
            return null;
        }

        if (!stored.StartsWith(SpecPrefix, StringComparison.Ordinal))
        {
            return IsName(stored) ? stored : null;
        }

        try
        {
            var kept = new JsonObject();
            foreach ((string name, JsonNode? value) in JsonNode.Parse(stored[SpecPrefix.Length..]) as JsonObject ?? [])
            {
                string? text = value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
                if (name.Equals("imageKey", StringComparison.OrdinalIgnoreCase))
                {
                    if (text?.StartsWith(BuiltIn, StringComparison.Ordinal) == true && IsName(text[BuiltIn.Length..]))
                    {
                        kept[name] = text;
                    }
                    else
                    {
                        pictureKey = text;
                    }
                }
                else if (Options.Contains(name) && (text is null ? value?.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False : IsName(text)))
                {
                    kept[name] = value!.DeepClone();
                }
            }

            return SpecPrefix + kept.ToJsonString();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsName(string text) => text.Length <= 60 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ' ');
}
