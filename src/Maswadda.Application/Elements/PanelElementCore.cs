using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>How a Panel card arranges its cards.</summary>
[JsonConverter(typeof(PanelArrangeConverter))]
public enum PanelArrange
{
    /// <summary>Every card stays where it was put.</summary>
    Free = 0,

    /// <summary>Cards below each other, in columns next to each other.</summary>
    Columns = 1,

    /// <summary>Rows of cells of one width.</summary>
    Grid = 2
}

/// <summary>Stored data of a Panel card: only how it arranges. Which cards are in it, the cards say (<see cref="CardGraph.PanelRules"/>).</summary>
public sealed record PanelElementData
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public PanelArrange Arrange { get; init; }
}

/// <summary>Core of the Panel card. Its own text is empty: the title says what it is, and its cards have their own text.</summary>
public sealed class PanelElementCore : ElementCoreBase<PanelElementData>
{
    public PanelElementCore(PanelElementData? data = null)
        : base(data ?? new PanelElementData())
    {
    }

    public PanelArrange Arrange => Data.Arrange;

    public static PanelElementCore Load(string? stored) => new(LoadData(stored, () => new PanelElementData()));

    public void SetArrange(PanelArrange arrange) => Data = Data with { Arrange = arrange };

    public override string ToPlainText() => string.Empty;
}

/// <summary>"columns" and "grid"; a word of a newer version is read as free, which moves no card.</summary>
internal sealed class PanelArrangeConverter : JsonConverter<PanelArrange>
{
    public override PanelArrange Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        if (reader.TokenType != System.Text.Json.JsonTokenType.String)
        {
            reader.Skip();
            return PanelArrange.Free;
        }

        return reader.GetString()?.ToLowerInvariant() switch
        {
            "columns" => PanelArrange.Columns,
            "grid" => PanelArrange.Grid,
            _ => PanelArrange.Free
        };
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, PanelArrange value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString().ToLowerInvariant());
}
