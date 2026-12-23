using System.Text;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>Which colour of a card "Apply to selected card" sets.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ColorApplyTarget>))]
public enum ColorApplyTarget
{
    Text,
    Background,
    Border,
    Accent
}

/// <summary>One colour swatch.</summary>
public sealed class PaletteSwatch
{
    public string Id { get; set; } = string.Empty;

    /// <summary>"#RRGGBB".</summary>
    public string Hex { get; set; } = "#000000";

    public string? Name { get; set; }
}

/// <summary>Stored data of a ColorPalette card.</summary>
public sealed class ColorPaletteElementData
{
    public List<PaletteSwatch> Swatches { get; set; } = [];

    /// <summary>Swatch id used as the text colour in the contrast check.</summary>
    public string? ContrastForegroundId { get; set; }

    /// <summary>Swatch id used as the background colour in the contrast check.</summary>
    public string? ContrastBackgroundId { get; set; }
}

/// <summary>A swatch with its colour parsed, for display.</summary>
public sealed record SwatchInfo(string Id, string? Name, ColorValue Color)
{
    public string Hex => Color.ToHex();

    public string Rgb => Color.ToRgbString();

    public string Hsl => Color.ToHslString();

    /// <summary>Black or white, for a label drawn on the swatch.</summary>
    public string LabelHex => Color.ReadableForeground().ToHex();

    /// <summary>The name, or the hex when the swatch is unnamed.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Hex : Name;
}

/// <summary>
/// ColorPalette element core: swatches with hex/RGB/HSL, add/remove/reorder/rename/recolour, click-to-copy hex text,
/// and a WCAG contrast ratio between two chosen swatches.
/// </summary>
public sealed partial class ColorPaletteElementCore : ElementCoreBase<ColorPaletteElementData>
{
    public ColorPaletteElementCore(ColorPaletteElementData? data = null)
        : base(data ?? CreateDefaultData())
    {
        Normalize();
    }

    public static ColorPaletteElementData CreateDefaultData()
    {
        var data = new ColorPaletteElementData
        {
            Swatches =
            [
                new PaletteSwatch { Id = ElementIds.New(), Hex = "#0F172A", Name = "Ink" },
                new PaletteSwatch { Id = ElementIds.New(), Hex = "#3B82F6", Name = "Blue" },
                new PaletteSwatch { Id = ElementIds.New(), Hex = "#10B981", Name = "Emerald" },
                new PaletteSwatch { Id = ElementIds.New(), Hex = "#F59E0B", Name = "Amber" },
                new PaletteSwatch { Id = ElementIds.New(), Hex = "#F8FAFC", Name = "Paper" }
            ]
        };
        data.ContrastForegroundId = data.Swatches[0].Id;
        data.ContrastBackgroundId = data.Swatches[^1].Id;
        return data;
    }

    /// <summary>
    /// Loads a card's TextContent. Non-JSON text is scanned for colours (one per line or comma-separated), so a pasted
    /// list of hex codes becomes a palette.
    /// </summary>
    public static ColorPaletteElementCore Load(string? stored) =>
        new(LoadData(stored, CreateDefaultData, FromColorList));

    public IReadOnlyList<SwatchInfo> Swatches =>
        Data.Swatches.Select(s => new SwatchInfo(s.Id, s.Name, ColorValue.Parse(s.Hex))).ToList();

    public string? ContrastForegroundId => Data.ContrastForegroundId;

    public string? ContrastBackgroundId => Data.ContrastBackgroundId;

    /// <summary>Adds a swatch from any colour text (#hex, rgb(), hsl()). Returns null when the text is not a colour.</summary>
    public SwatchInfo? Add(string colorText, string? name = null)
    {
        if (!ColorValue.TryParse(colorText, out ColorValue color))
        {
            return null;
        }

        var swatch = new PaletteSwatch { Id = ElementIds.New(), Hex = color.ToHex(), Name = CleanName(name) };
        Data.Swatches.Add(swatch);
        EnsureContrastPair();
        return new SwatchInfo(swatch.Id, swatch.Name, color);
    }

    /// <summary>Adds every colour found in <paramref name="text"/> (separated by lines, commas, semicolons or spaces). Returns the count added.</summary>
    public int AddMany(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        int added = 0;
        foreach (string line in text.Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Add(line) is not null)
            {
                added++;
                continue;
            }

            foreach (string token in line.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (token.StartsWith('#') && Add(token) is not null)
                {
                    added++;
                }
            }
        }

        return added;
    }

    public bool Remove(string id)
    {
        int removed = Data.Swatches.RemoveAll(s => s.Id == id);
        if (removed == 0)
        {
            return false;
        }

        if (Data.ContrastForegroundId == id)
        {
            Data.ContrastForegroundId = null;
        }

        if (Data.ContrastBackgroundId == id)
        {
            Data.ContrastBackgroundId = null;
        }

        EnsureContrastPair();
        return true;
    }

    /// <summary>Moves a swatch to <paramref name="newIndex"/> (clamped). Returns false when the id is unknown.</summary>
    public bool Move(string id, int newIndex) => ListReorder.Move(Data.Swatches, s => s.Id == id, newIndex);

    public bool MoveLeft(string id) => IndexOf(id) is int i and > 0 && Move(id, i - 1);

    public bool MoveRight(string id) => IndexOf(id) is int i and >= 0 && i < Data.Swatches.Count - 1 && Move(id, i + 1);

    /// <summary>Changes a swatch's colour. Returns false when the id is unknown or the text is not a colour.</summary>
    public bool SetColor(string id, string colorText)
    {
        PaletteSwatch? swatch = Find(id);
        string? hex = ColorValue.NormalizeHex(colorText);
        if (swatch is null || hex is null)
        {
            return false;
        }

        swatch.Hex = hex;
        return true;
    }

    public bool Rename(string id, string? name)
    {
        PaletteSwatch? swatch = Find(id);
        if (swatch is null)
        {
            return false;
        }

        swatch.Name = CleanName(name);
        return true;
    }

    /// <summary>The text "click to copy" puts on the clipboard: "#RRGGBB".</summary>
    public string? CopyText(string id) => Find(id)?.Hex;

    /// <summary>Chooses the two swatches compared by <see cref="GetContrast"/>.</summary>
    public bool SetContrastPair(string foregroundId, string backgroundId)
    {
        if (Find(foregroundId) is null || Find(backgroundId) is null)
        {
            return false;
        }

        Data.ContrastForegroundId = foregroundId;
        Data.ContrastBackgroundId = backgroundId;
        return true;
    }

    /// <summary>WCAG contrast of the chosen pair, or null with fewer than two swatches.</summary>
    public ContrastReport? GetContrast()
    {
        (PaletteSwatch? fg, PaletteSwatch? bg) = ContrastSwatches();
        return fg is null || bg is null ? null : ColorValue.Contrast(ColorValue.Parse(fg.Hex), ColorValue.Parse(bg.Hex));
    }

    /// <summary>One line per swatch: "Name  #RRGGBB  rgb(…)  hsl(…)", then the contrast line.</summary>
    public override string ToPlainText()
    {
        var sb = new StringBuilder();
        foreach (SwatchInfo swatch in Swatches)
        {
            if (!string.IsNullOrWhiteSpace(swatch.Name))
            {
                sb.Append(swatch.Name).Append("  ");
            }

            sb.Append(swatch.Hex).Append("  ").Append(swatch.Rgb).Append("  ").Append(swatch.Hsl).Append('\n');
        }

        string? contrast = ContrastLine(markdown: false);
        if (contrast is not null)
        {
            sb.Append(contrast).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>The title heading, a table of swatches (name, hex, RGB, HSL) and the contrast verdict.</summary>
    public override string ToMarkdown(string title)
    {
        string table = MarkdownBlocks.Table(
            ["Name", "Hex", "RGB", "HSL"],
            Swatches.Select(s => (IReadOnlyList<string>)[s.Name ?? string.Empty, MarkdownBlocks.InlineCode(s.Hex), s.Rgb, s.Hsl]));
        string? contrast = ContrastLine(markdown: true);
        return MarkdownBlocks.Heading(title) + (contrast is null ? table : table + "\n\n" + contrast);
    }

    private string? ContrastLine(bool markdown)
    {
        ContrastReport? report = GetContrast();
        (PaletteSwatch? fg, PaletteSwatch? bg) = ContrastSwatches();
        if (report is null || fg is null || bg is null)
        {
            return null;
        }

        return markdown
            ? $"Contrast {MarkdownName(fg)} on {MarkdownName(bg)}: **{report.RatioText}** ({report.Rating})"
            : $"Contrast {fg.Name ?? fg.Hex} on {bg.Name ?? bg.Hex}: {report.RatioText} ({report.Rating})";

        static string MarkdownName(PaletteSwatch swatch) =>
            swatch.Name is null ? MarkdownBlocks.InlineCode(swatch.Hex) : MarkdownBlocks.EscapeInline(swatch.Name);
    }

    private void Normalize()
    {
        Data.Swatches ??= [];
        Data.Swatches.RemoveAll(s => s is null || ColorValue.NormalizeHex(s.Hex) is null);
        ElementIds.EnsureUnique(Data.Swatches, s => s.Id, (s, id) => s.Id = id);
        foreach (PaletteSwatch swatch in Data.Swatches)
        {
            swatch.Hex = ColorValue.NormalizeHex(swatch.Hex)!;
            swatch.Name = CleanName(swatch.Name);
        }

        if (Data.ContrastForegroundId is not null && Find(Data.ContrastForegroundId) is null)
        {
            Data.ContrastForegroundId = null;
        }

        if (Data.ContrastBackgroundId is not null && Find(Data.ContrastBackgroundId) is null)
        {
            Data.ContrastBackgroundId = null;
        }

        EnsureContrastPair();
    }

    /// <summary>With two or more swatches, makes sure both contrast slots point at swatches (darkest on lightest by default).</summary>
    private void EnsureContrastPair()
    {
        if (Data.Swatches.Count < 2)
        {
            return;
        }

        if (Data.ContrastForegroundId is not null && Data.ContrastBackgroundId is not null)
        {
            return;
        }

        List<PaletteSwatch> byLuminance = Data.Swatches
            .OrderBy(s => ColorValue.Parse(s.Hex).RelativeLuminance())
            .ToList();
        Data.ContrastForegroundId ??= byLuminance[0].Id == Data.ContrastBackgroundId ? byLuminance[^1].Id : byLuminance[0].Id;
        Data.ContrastBackgroundId ??= byLuminance[^1].Id == Data.ContrastForegroundId ? byLuminance[0].Id : byLuminance[^1].Id;
    }

    private PaletteSwatch? Find(string id) => Data.Swatches.Find(s => s.Id == id);

    private (PaletteSwatch? Foreground, PaletteSwatch? Background) ContrastSwatches() =>
        (Data.ContrastForegroundId is null ? null : Find(Data.ContrastForegroundId),
         Data.ContrastBackgroundId is null ? null : Find(Data.ContrastBackgroundId));

    private int? IndexOf(string id)
    {
        int index = Data.Swatches.FindIndex(s => s.Id == id);
        return index < 0 ? null : index;
    }

    private static ColorPaletteElementData? FromColorList(string text)
    {
        var core = new ColorPaletteElementCore(new ColorPaletteElementData());
        return core.AddMany(text) > 0 ? core.Data : null;
    }

    private static string? CleanName(string? name) => string.IsNullOrWhiteSpace(name) ? null : ElementText.OneLine(name);
}
