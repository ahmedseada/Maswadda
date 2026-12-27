using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>A format of the model's weights in the list.</summary>
public sealed class ChatFormatRow(WeightFormat format, bool isUsed)
{
    public WeightFormat Format { get; } = format;

    public string Title => Format.Name;

    public string Size => Format.Bytes > 0 ? AiGuidance.FormatBytes(Format.Bytes) : string.Empty;

    /// <summary>The next message uses it.</summary>
    public bool IsUsed { get; } = isUsed;

    public WeightFit Fit => Format.Fit;

    public string FitText => Fit switch
    {
        WeightFit.Fits => "Fits",
        WeightFit.Partly => "Partly on the GPU",
        WeightFit.OnProcessor => "On the processor",
        WeightFit.DoesNotFit => "Won't fit",
        _ => "Not known"
    };

    /// <summary>What to know before choosing it, or empty.</summary>
    public string Note => string.Join(" · ", new[]
    {
        IsUsed ? "In use" : null,
        Format.GainsNothing ? "Not smaller than what is stored: gains nothing" : null,
        Format.IsMixed ? "Takes a little more: Idrak keeps some parts larger. It first measures the model, up to 15 minutes" : null
    }.OfType<string>());

    /// <summary>Idrak's own words on it.</summary>
    public string Detail => Format.Detail;

    /// <summary>What a screen reader says.</summary>
    public string Spoken => string.Join(", ", new[] { Title, Size, FitText, Note }.Where(t => t.Length > 0));
}

/// <summary>Reads what is typed; the error is null when it is right.</summary>
public delegate string? ChatFieldCheck(string text);

/// <summary>A number the user may type; an empty box is the default.</summary>
public sealed class ChatNumberField(string label, string help, ChatFieldCheck check) : ObservableObject
{
    private string _text = string.Empty;
    private string _usual = string.Empty;
    private string? _error;

    public string Label { get; } = label;

    public string Help { get; } = help;

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                Error = check(_text);
            }
        }
    }

    /// <summary>The default, shown in the empty box.</summary>
    public string Usual
    {
        get => _usual;
        internal set => SetProperty(ref _usual, value);
    }

    /// <summary>Why the number cannot be used, or null.</summary>
    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    internal void Recheck() => Error = check(_text);
}

/// <summary>Where the layers go. <paramref name="Name"/> null is Idrak's own choice.</summary>
public sealed record ChatPlacement(string? Name, string Label)
{
    internal static ChatPlacement Of(string name) => new(name, name switch
    {
        "device" => "All on the GPU",
        "split" => "Split with the processor",
        "stream" => "All on the GPU, the rest read from main memory",
        _ => name
    });

    public override string ToString() => Label;
}
