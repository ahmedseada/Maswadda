using System.Text;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>How the diff is laid out on the card.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiffViewMode>))]
public enum DiffViewMode
{
    SideBySide,
    Inline
}

/// <summary>Stored data of a TextDiff card.</summary>
public sealed class TextDiffElementData
{
    public string Left { get; set; } = string.Empty;

    public string Right { get; set; } = string.Empty;

    public string LeftLabel { get; set; } = TextDiffElementCore.DefaultLeftLabel;

    public string RightLabel { get; set; } = TextDiffElementCore.DefaultRightLabel;

    public DiffViewMode Mode { get; set; } = DiffViewMode.SideBySide;

    public bool IgnoreWhitespace { get; set; }

    public bool IgnoreCase { get; set; }
}

/// <summary>TextDiff element core: two texts, a side-by-side or inline diff with highlights, swap and ignore options.</summary>
public sealed partial class TextDiffElementCore : ElementCoreBase<TextDiffElementData>
{
    public const string DefaultLeftLabel = "Original";
    public const string DefaultRightLabel = "Changed";

    private TextDiffResult? _result;

    public TextDiffElementCore(TextDiffElementData? data = null)
        : base(data ?? CreateDefaultData())
    {
        Data.Left ??= string.Empty;
        Data.Right ??= string.Empty;
        Data.LeftLabel = string.IsNullOrWhiteSpace(Data.LeftLabel) ? DefaultLeftLabel : Data.LeftLabel;
        Data.RightLabel = string.IsNullOrWhiteSpace(Data.RightLabel) ? DefaultRightLabel : Data.RightLabel;
    }

    public static TextDiffElementData CreateDefaultData() => new()
    {
        Left = "The quick brown fox\njumps over the dog.\nSee you soon.",
        Right = "The quick red fox\njumps over the lazy dog.\nSee you soon.\nBye!"
    };

    /// <summary>Loads a card's TextContent; non-JSON text (e.g. from an older card) becomes the left pane.</summary>
    public static TextDiffElementCore Load(string? stored) =>
        new(LoadData(stored, CreateDefaultData, legacy => new TextDiffElementData { Left = legacy }));

    /// <summary>A diff of two cards' text, labelled with their titles ("Compare selected cards").</summary>
    public static TextDiffElementCore FromTexts(string? leftLabel, string? leftText, string? rightLabel, string? rightText) =>
        new(new TextDiffElementData
        {
            Left = leftText ?? string.Empty,
            Right = rightText ?? string.Empty,
            LeftLabel = string.IsNullOrWhiteSpace(leftLabel) ? DefaultLeftLabel : leftLabel.Trim(),
            RightLabel = string.IsNullOrWhiteSpace(rightLabel) ? DefaultRightLabel : rightLabel.Trim()
        });

    public string Left
    {
        get => Data.Left;
        set
        {
            string next = value ?? string.Empty;
            if (next != Data.Left)
            {
                Data.Left = next;
                _result = null;
            }
        }
    }

    public string Right
    {
        get => Data.Right;
        set
        {
            string next = value ?? string.Empty;
            if (next != Data.Right)
            {
                Data.Right = next;
                _result = null;
            }
        }
    }

    public string LeftLabel
    {
        get => Data.LeftLabel;
        set => Data.LeftLabel = string.IsNullOrWhiteSpace(value) ? DefaultLeftLabel : value.Trim();
    }

    public string RightLabel
    {
        get => Data.RightLabel;
        set => Data.RightLabel = string.IsNullOrWhiteSpace(value) ? DefaultRightLabel : value.Trim();
    }

    public DiffViewMode Mode
    {
        get => Data.Mode;
        set => Data.Mode = value;
    }

    public bool IgnoreWhitespace
    {
        get => Data.IgnoreWhitespace;
        set
        {
            if (value != Data.IgnoreWhitespace)
            {
                Data.IgnoreWhitespace = value;
                _result = null;
            }
        }
    }

    public bool IgnoreCase
    {
        get => Data.IgnoreCase;
        set
        {
            if (value != Data.IgnoreCase)
            {
                Data.IgnoreCase = value;
                _result = null;
            }
        }
    }

    /// <summary>The comparison for the current texts and options (cached until they change).</summary>
    public TextDiffResult Compute() =>
        _result ??= TextDiffEngine.Compare(Data.Left, Data.Right, Data.IgnoreWhitespace, Data.IgnoreCase);

    /// <summary>Swaps the texts and their labels.</summary>
    public void Swap()
    {
        (Data.Left, Data.Right) = (Data.Right, Data.Left);
        (Data.LeftLabel, Data.RightLabel) = (Data.RightLabel, Data.LeftLabel);
        _result = null;
    }

    /// <summary>Unified-style text: a "--- left / +++ right" header, then "- ", "+ " and "  " prefixed lines.</summary>
    public string ToUnifiedText()
    {
        var sb = new StringBuilder();
        sb.Append("--- ").Append(Data.LeftLabel).Append('\n');
        sb.Append("+++ ").Append(Data.RightLabel).Append('\n');
        foreach (InlineDiffLine line in Compute().Inline)
        {
            sb.Append(line.Prefix).Append(line.Text).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>The unified diff text.</summary>
    public override string ToPlainText() => ToUnifiedText();

    /// <summary>The title heading, a change summary and the diff in a fenced "diff" block.</summary>
    public override string ToMarkdown(string title)
    {
        DiffStatistics stats = Compute().Statistics;
        string summary =
            $"**{MarkdownBlocks.EscapeInline(Data.LeftLabel)}** → **{MarkdownBlocks.EscapeInline(Data.RightLabel)}**: {stats.Summary}";
        return MarkdownBlocks.Heading(title) + summary + "\n\n" + MarkdownBlocks.Fence(ToUnifiedText(), "diff");
    }
}
