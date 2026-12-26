using System.Text;
using Maswadda.Application.McpCards;

namespace Maswadda.Application.Elements;

/// <summary>Core of the MCP Tool card. Changing or loading it never runs the tool: only <see cref="IMcpToolCardRunner"/> does.</summary>
public sealed class McpToolElementCore : ElementCoreBase<McpToolData>
{
    public McpToolElementCore(McpToolData? data = null)
        : base(McpToolData.Normalize(data ?? new McpToolData()))
    {
    }

    public static McpToolElementCore Load(string? stored) => new(LoadData(stored, () => new McpToolData()));

    public void Set(McpToolData data) => Data = McpToolData.Normalize(data);

    public void SetValue(string field, string value)
    {
        var values = new Dictionary<string, string>(Data.Values) { [field] = value };
        Set(Data with { Values = values });
    }

    /// <summary>The tool and its fields, without the answer: for programs outside Maswadda.</summary>
    public string Request()
    {
        if (!Data.HasTool)
        {
            return string.Empty;
        }

        var text = new StringBuilder($"{Data.Server}: {Data.Tool}");
        foreach ((string name, string value) in Data.Values)
        {
            text.Append('\n').Append(name.Length == 0 ? string.Empty : name + ": ").Append(value);
        }

        return text.ToString();
    }

    public override string ToPlainText() => Data.Answer is { Text.Length: > 0 } answer ? $"{Request()}\n\n{answer.Text}" : Request();
}
