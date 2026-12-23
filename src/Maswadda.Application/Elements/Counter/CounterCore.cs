using System.Text.Json.Serialization;
using Maswadda.Application.Elements.Shared;

namespace Maswadda.Application.Elements.Counter;

/// <summary>Whether the card counts freely or tracks progress towards a target.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CounterMode>))]
public enum CounterMode
{
    Counter,
    Progress
}

/// <summary>Stored data of a Counter card.</summary>
public sealed class CounterData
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
public sealed class CounterCore : IElementCore
{
    public const int DefaultBarWidth = 20;

    private readonly CounterData _data;

    public CounterCore()
        : this(new CounterData())
    {
    }

    public CounterCore(CounterData data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _data.Step = _data.Step > 0 ? _data.Step : 1;
        _data.Target = _data.Target > 0 ? _data.Target : 100;
        _data.Unit = string.IsNullOrWhiteSpace(_data.Unit) ? null : _data.Unit.Trim();
        if (!Enum.IsDefined(_data.Mode))
        {
            _data.Mode = CounterMode.Counter;
        }

        ClampToMode();
    }

    /// <summary>Loads a card's TextContent; a bare number becomes the counter's value.</summary>
    public static CounterCore FromJson(string? textContent)
    {
        if (ElementDataLoader.TryLoad(textContent, out CounterData? data))
        {
            return new CounterCore(data);
        }

        return InvariantNumber.TryParse(textContent, out decimal value)
            ? new CounterCore(new CounterData { Value = value })
            : new CounterCore();
    }

    public string ToJson() => ElementJson.Serialize(_data);

    public CounterMode Mode
    {
        get => _data.Mode;
        set
        {
            _data.Mode = Enum.IsDefined(value) ? value : CounterMode.Counter;
            ClampToMode();
        }
    }

    public decimal Value
    {
        get => _data.Value;
        set
        {
            _data.Value = value;
            ClampToMode();
        }
    }

    /// <summary>Step for + and −; zero or negative input is ignored.</summary>
    public decimal Step
    {
        get => _data.Step;
        set
        {
            if (value > 0)
            {
                _data.Step = value;
            }
        }
    }

    public decimal ResetValue
    {
        get => _data.ResetValue;
        set => _data.ResetValue = value;
    }

    /// <summary>Progress goal; zero or negative input is ignored.</summary>
    public decimal Target
    {
        get => _data.Target;
        set
        {
            if (value > 0)
            {
                _data.Target = value;
                ClampToMode();
            }
        }
    }

    public string? Unit
    {
        get => _data.Unit;
        set => _data.Unit = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Adds one step (progress stops at the target). Returns the new value.</summary>
    public decimal Increment()
    {
        Value = _data.Value + _data.Step;
        return _data.Value;
    }

    /// <summary>Removes one step (progress stops at 0). Returns the new value.</summary>
    public decimal Decrement()
    {
        Value = _data.Value - _data.Step;
        return _data.Value;
    }

    /// <summary>Counter mode returns to <see cref="ResetValue"/>; progress mode returns to 0.</summary>
    public void Reset() => Value = _data.Mode == CounterMode.Progress ? 0 : _data.ResetValue;

    /// <summary>Progress towards the target, 0–100.</summary>
    public double Percent => _data.Target <= 0 ? 0 : Math.Clamp((double)(_data.Value / _data.Target * 100), 0, 100);

    public bool IsComplete => _data.Mode == CounterMode.Progress && _data.Value >= _data.Target;

    /// <summary>The value as text, e.g. "12" or "2.5".</summary>
    public string ValueText => InvariantNumber.Format(_data.Value);

    /// <summary>"45 / 100 km (45%)" in progress mode; "12 km" in counter mode.</summary>
    public string DisplayText
    {
        get
        {
            string unit = _data.Unit is null ? string.Empty : " " + _data.Unit;
            return _data.Mode == CounterMode.Progress
                ? $"{ValueText} / {InvariantNumber.Format(_data.Target)}{unit} ({InvariantNumber.Format(Percent, 0)}%)"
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
    public string ToPlainText() => DisplayText;

    /// <summary>The title heading and the bold value; progress mode adds a text bar.</summary>
    public string ToMarkdown(string title)
    {
        string body = _data.Mode == CounterMode.Progress
            ? $"**{MarkdownText.EscapeInline(DisplayText)}**\n\n`{ProgressBar()}`"
            : $"**{MarkdownText.EscapeInline(DisplayText)}**";
        return MarkdownText.Document(title, body);
    }

    private void ClampToMode()
    {
        if (_data.Mode == CounterMode.Progress)
        {
            _data.Value = Math.Clamp(_data.Value, 0, _data.Target);
        }
    }
}
