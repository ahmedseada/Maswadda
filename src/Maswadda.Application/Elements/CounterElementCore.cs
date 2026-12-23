using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>Whether the card counts freely or tracks progress towards a target.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CounterMode>))]
public enum CounterMode
{
    Counter,
    Progress
}

/// <summary>Stored data of a Counter card.</summary>
public sealed class CounterElementData
{
    public CounterMode Mode { get; set; } = CounterMode.Counter;

    public decimal Value { get; set; }

    /// <summary>Amount added or removed by + and − (always positive).</summary>
    public decimal Step { get; set; } = 1;

    /// <summary>Value that Reset returns to in counter mode.</summary>
    public decimal ResetValue { get; set; }

    /// <summary>Goal in progress mode (always positive).</summary>
    public decimal Target { get; set; } = 100;

    /// <summary>Optional unit shown after the number ("km", "pages").</summary>
    public string? Unit { get; set; }
}

/// <summary>
/// Counter element core: counter mode (+/−/reset with a custom step) and progress mode (value of target, percent and a
/// bar). Decimal arithmetic, so 0.1 steps never drift.
/// </summary>
public sealed partial class CounterElementCore : ElementCoreBase<CounterElementData>
{
    public const int DefaultBarWidth = 20;

    public CounterElementCore(CounterElementData? data = null)
        : base(data ?? new CounterElementData())
    {
        Data.Step = Data.Step > 0 ? Data.Step : 1;
        Data.Target = Data.Target > 0 ? Data.Target : 100;
        Data.Unit = string.IsNullOrWhiteSpace(Data.Unit) ? null : Data.Unit.Trim();
        if (!Enum.IsDefined(Data.Mode))
        {
            Data.Mode = CounterMode.Counter;
        }

        ClampToMode();
    }

    /// <summary>Loads a card's TextContent; a bare number becomes the counter's value.</summary>
    public static CounterElementCore Load(string? stored) =>
        new(LoadData(
            stored,
            () => new CounterElementData(),
            legacy => InvariantNumber.TryParse(legacy, out decimal value) ? new CounterElementData { Value = value } : null));

    public CounterMode Mode
    {
        get => Data.Mode;
        set
        {
            Data.Mode = Enum.IsDefined(value) ? value : CounterMode.Counter;
            ClampToMode();
        }
    }

    public decimal Value
    {
        get => Data.Value;
        set
        {
            Data.Value = value;
            ClampToMode();
        }
    }

    /// <summary>Step for + and −; zero or negative input is ignored.</summary>
    public decimal Step
    {
        get => Data.Step;
        set
        {
            if (value > 0)
            {
                Data.Step = value;
            }
        }
    }

    public decimal ResetValue
    {
        get => Data.ResetValue;
        set => Data.ResetValue = value;
    }

    /// <summary>Progress goal; zero or negative input is ignored.</summary>
    public decimal Target
    {
        get => Data.Target;
        set
        {
            if (value > 0)
            {
                Data.Target = value;
                ClampToMode();
            }
        }
    }

    public string? Unit
    {
        get => Data.Unit;
        set => Data.Unit = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Adds one step (progress stops at the target). Returns the new value.</summary>
    public decimal Increment()
    {
        Value = Data.Value + Data.Step;
        return Data.Value;
    }

    /// <summary>Removes one step (progress stops at 0). Returns the new value.</summary>
    public decimal Decrement()
    {
        Value = Data.Value - Data.Step;
        return Data.Value;
    }

    /// <summary>Counter mode returns to <see cref="ResetValue"/>; progress mode returns to 0.</summary>
    public void Reset() => Value = Data.Mode == CounterMode.Progress ? 0 : Data.ResetValue;

    /// <summary>Progress towards the target, 0–100.</summary>
    public double Percent => Data.Target <= 0 ? 0 : Math.Clamp((double)(Data.Value / Data.Target * 100), 0, 100);

    public bool IsComplete => Data.Mode == CounterMode.Progress && Data.Value >= Data.Target;

    /// <summary>The value as text, e.g. "12" or "2.5".</summary>
    public string ValueText => InvariantNumber.Format(Data.Value);

    /// <summary>"45 / 100 km (45%)" in progress mode; "12 km" in counter mode.</summary>
    public string DisplayText
    {
        get
        {
            string unit = Data.Unit is null ? string.Empty : " " + Data.Unit;
            return Data.Mode == CounterMode.Progress
                ? $"{ValueText} / {InvariantNumber.Format(Data.Target)}{unit} ({InvariantNumber.Format(Percent, 0)}%)"
                : $"{ValueText}{unit}";
        }
    }

    /// <summary>A text bar such as "█████░░░░░" with <paramref name="width"/> cells.</summary>
    public string ProgressBar(int width = DefaultBarWidth)
    {
        int cells = Math.Max(1, width);
        int filled = (int)Math.Round(Percent / 100 * cells, MidpointRounding.AwayFromZero);
        return new string('█', filled) + new string('░', cells - filled);
    }

    /// <summary>"12 km", or "45 / 100 km (45%)".</summary>
    public override string ToPlainText() => DisplayText;

    /// <summary>The title heading and the bold value; progress mode adds a text bar.</summary>
    public override string ToMarkdown(string title)
    {
        string body = Data.Mode == CounterMode.Progress
            ? $"**{MarkdownBlocks.EscapeInline(DisplayText)}**\n\n`{ProgressBar()}`"
            : $"**{MarkdownBlocks.EscapeInline(DisplayText)}**";
        return MarkdownBlocks.Heading(title) + body;
    }

    private void ClampToMode()
    {
        if (Data.Mode == CounterMode.Progress)
        {
            Data.Value = Math.Clamp(Data.Value, 0, Data.Target);
        }
    }
}
