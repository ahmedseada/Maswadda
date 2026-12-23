using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.App.CanvasLayer;

/// <summary>How a background image fills the area behind the cards.</summary>
public enum BackgroundImageFit
{
    /// <summary>Cover the whole area, cropping the overflow (keeps proportions).</summary>
    Fill = 0,

    /// <summary>Show the whole image inside the area (keeps proportions, may leave bands).</summary>
    Fit = 1,

    /// <summary>Stretch to the area exactly (may distort).</summary>
    Stretch = 2,

    /// <summary>Repeat the image at its natural size.</summary>
    Tile = 3,

    /// <summary>One image at natural size in the middle.</summary>
    Center = 4
}

/// <summary>
/// A pad's complete background: a pattern preset and, optionally, an image with its display options. Stored per pad in
/// <c>boards.canvas_background</c> (and as the "new pad" default in settings). A pattern-only background is stored as the
/// bare preset id ("Dots"), exactly as before, so old boards and other code keep working; anything else is stored as
/// <c>spec:</c> followed by JSON.
/// </summary>
public sealed record CanvasBackgroundSpec
{
    public const string SpecPrefix = "spec:";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static CanvasBackgroundSpec Default { get; } = new();

    /// <summary>Pattern preset id (see <see cref="CanvasBackgroundPresets"/>); "Solid" for none.</summary>
    public string PatternId { get; init; } = CanvasBackgroundPresets.DefaultId;

    /// <summary>Image key: <c>bg:&lt;file&gt;</c> (a copy in the vault background library) or <c>builtin:&lt;name&gt;</c>; null for no image.</summary>
    public string? ImageKey { get; init; }

    public BackgroundImageFit Fit { get; init; } = BackgroundImageFit.Fill;

    /// <summary>Image opacity, 0.1 – 1.</summary>
    public double Opacity { get; init; } = 1.0;

    /// <summary>Theme-coloured veil over the image so cards stay readable, 0 – 0.85.</summary>
    public double Dim { get; init; } = 0.25;

    /// <summary>Gaussian blur radius in pixels, 0 – 30.</summary>
    public double Blur { get; init; }

    /// <summary>Draw the pattern on top of the image.</summary>
    public bool PatternOverImage { get; init; }

    /// <summary>False: the image stays fixed to the window like a wallpaper. True: it pans and zooms with the cards.</summary>
    public bool MovesWithCanvas { get; init; }

    [JsonIgnore]
    public bool HasImage => !string.IsNullOrWhiteSpace(ImageKey);

    /// <summary>Whether the pattern layer is drawn (patterns hide under an image unless "pattern over image" is on).</summary>
    [JsonIgnore]
    public bool ShowsPattern => !HasImage || PatternOverImage;

    /// <summary>Clamps every option into its allowed range.</summary>
    public CanvasBackgroundSpec Normalized() => this with
    {
        PatternId = CanvasBackgroundPresets.Resolve(PatternId).Id,
        ImageKey = string.IsNullOrWhiteSpace(ImageKey) ? null : ImageKey.Trim(),
        Opacity = Clamp(Opacity, 0.1, 1.0, 1.0),
        Dim = Clamp(Dim, 0.0, 0.85, 0.25),
        Blur = Clamp(Blur, 0.0, 30.0, 0.0),
        Fit = Enum.IsDefined(Fit) ? Fit : BackgroundImageFit.Fill
    };

    /// <summary>Serializes for storage: the bare preset id when there is no image, otherwise <c>spec:</c> + JSON.</summary>
    public string Serialize()
    {
        CanvasBackgroundSpec normalized = Normalized();
        return normalized.HasImage
            ? SpecPrefix + JsonSerializer.Serialize(normalized, JsonOptions)
            : normalized.PatternId;
    }

    /// <summary>Reads a stored value. Bare ids (old boards) become a pattern-only spec; unreadable values fall back to the default.</summary>
    public static CanvasBackgroundSpec Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return Default;
        }

        string trimmed = stored.Trim();
        if (!trimmed.StartsWith(SpecPrefix, StringComparison.Ordinal))
        {
            return new CanvasBackgroundSpec { PatternId = CanvasBackgroundPresets.Resolve(trimmed).Id };
        }

        try
        {
            CanvasBackgroundSpec? parsed = JsonSerializer.Deserialize<CanvasBackgroundSpec>(trimmed[SpecPrefix.Length..], JsonOptions);
            return (parsed ?? Default).Normalized();
        }
        catch (JsonException)
        {
            return Default;
        }
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsNaN(value) || double.IsInfinity(value) ? fallback : Math.Clamp(value, min, max);
}
