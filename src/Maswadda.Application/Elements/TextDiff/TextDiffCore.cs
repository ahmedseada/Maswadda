using System.Text;
using System.Text.Json.Serialization;
using Maswadda.Application.Elements.Shared;

namespace Maswadda.Application.Elements.TextDiff;

/// <summary>How the diff is laid out on the card.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiffViewMode>))]
public enum DiffViewMode
{
    SideBySide,
    Inline
}

/// <summary>Stored data of a TextDiff card.</summary>
public sealed class TextDiffData
{
    public string Left { get; set; } = string.Empty;

    public string Right { get; set; } = string.Empty;

    public string LeftLabel { get; set; } = TextDiffCore.DefaultLeftLabel;

    public string RightLabel { get; set; } = TextDiffCore.DefaultRightLabel;

    public DiffViewMode Mode { get; set; } = DiffViewMode.SideBySide;

    public bool IgnoreWhitespace { get; set; }

    public bool IgnoreCase { get; set; }
}

/// <summary>TextDiff element core: two texts, a side-by-side or inline diff with highlights, swap and ignore options.</summary>
public sealed class TextDiffCore : IElementCore
{
    public const string DefaultLeftLabel = "Original";
    public const string DefaultRightLabel = "Changed";

    private readonly TextDiffData _data;
    private TextDiffResult? _result;

    public TextDiffCore()
        : this(CreateDefaultData())
    {
    }

    public TextDiffCore(TextDiffData data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _data.Left ??= string.Empty;
        _data.Right ??= string.Empty;
        _data.LeftLabel = string.IsNullOrWhiteSpace(_data.LeftLabel) ? DefaultLeftLabel : _data.LeftLabel;
        _data.RightLabel = string.IsNullOrWhiteSpace(_data.RightLabel) ? DefaultRightLabel : _data.RightLabel;
    }

    public static TextDiffData CreateDefaultData() => new()
    {
        Left = "The quick brown fox\njumps over the dog.\nSee you soon.",
        Right = "The quick red fox\njumps over the lazy dog.\nSee you soon.\nBye!"
    };

    /// <summary>Loads a card's TextContent; non-JSON text (e.g. from an older card) becomes the left pane.</summary>
    public static TextDiffCore FromJson(string? textContent)
    {
        if (ElementDataLoader.TryLoad(textContent, out TextDiffData? data))
        {
            return new TextDiffCore(data);
        }

        return string.IsNullOrWhiteSpace(textContent)
            ? new TextDiffCore()
            : new TextDiffCore(new TextDiffData { Left = textContent });
    }

    /// <summary>A diff of two cards' text, labelled with their titles ("Compare selected cards").</summary>
    public static TextDiffCore FromTexts(string? leftLabel, string? leftText, string? rightLabel, string? rightText) =>
        new(new TextDiffData
        {
            Left = leftText ?? string.Empty,
            Right = rightText ?? string.Empty,
            LeftLabel = string.IsNullOrWhiteSpace(leftLabel) ? DefaultLeftLabel : leftLabel.Trim(),
            RightLabel = string.IsNullOrWhiteSpace(rightLabel) ? DefaultRightLabel : rightLabel.Trim()
        });

    public string ToJson() => ElementJson.Serialize(_data);

    public string Left
    {
        get => _data.Left;
        set
        {
            string next = value ?? string.Empty;
            if (next != _data.Left)
            {
                _data.Left = next;
                _result = null;
            }
        }
    }

    public string Right
    {
        get => _data.Right;
        set
        {
            string next = value ?? string.Empty;
            if (next != _data.Right)
            {
                _data.Right = next;
                _result = null;
            }
        }
    }

    public string LeftLabel
    {
        get => _data.LeftLabel;
        set => _data.LeftLabel = string.IsNullOrWhiteSpace(value) ? DefaultLeftLabel : value.Trim();
    }

    public string RightLabel
    {
        get => _data.RightLabel;
        set => _data.RightLabel = string.IsNullOrWhiteSpace(value) ? DefaultRightLabel : value.Trim();
    }

    public DiffViewMode Mode
    {
        get => _data.Mode;
        set => _data.Mode = value;
    }

    public bool IgnoreWhitespace
    {
        get => _data.IgnoreWhitespace;
        set
        {
            if (value != _data.IgnoreWhitespace)
            {
                _data.IgnoreWhitespace = value;
                _result = null;
            }
        }
    }

    public bool IgnoreCase
    {
        get => _data.IgnoreCase;
        set
        {
            if (value != _data.IgnoreCase)
            {
                _data.IgnoreCase = value;
                _result = null;
            }
        }
    }

    /// <summary>The comparison for the current texts and options (cached until they change).</summary>
    public TextDiffResult Compute() =>
        _result ??= TextDiffEngine.Compare(_data.Left, _data.Right, _data.IgnoreWhitespace, _data.IgnoreCase);

    /// <summary>Swaps the texts and their labels.</summary>
    public void Swap()
    {
        (_data.Left, _data.Right) = (_data.Right, _data.Left);
        (_data.LeftLabel, _data.RightLabel) = (_data.RightLabel, _data.LeftLabel);
        _result = null;
    }

    /// <summary>Unified-style text: a "--- left / +++ right" header, then "- ", "+ " and "  " prefixed lines.</summary>
    public string ToUnifiedText()
    {
        var sb = new StringBuilder();
        sb.Append("--- ").Append(_data.LeftLabel).Append('\n');
        sb.Append("+++ ").Append(_data.RightLabel).Append('\n');
        foreach (InlineDiffLine line in Compute().Inline)
        {
            sb.Append(line.Prefix).Append(line.Text).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>The unified diff text.</summary>
    public string ToPlainText() => ToUnifiedText();

    /// <summary>The title heading, a change summary and the diff in a fenced "diff" block.</summary>
    public string ToMarkdown(string title)
    {
        DiffStatistics stats = Compute().Statistics;
        string summary =
            $"**{MarkdownText.EscapeInline(_data.LeftLabel)}** → **{MarkdownText.EscapeInline(_data.RightLabel)}**: {stats.Summary}";
        return MarkdownText.Document(title, summary + "\n\n" + MarkdownText.FencedCode(ToUnifiedText(), "diff"));
    }
}
