using Maswadda.Application.Ports;

namespace Maswadda.Application.McpCards;

/// <summary>The last answer of a tool, as the card keeps it.</summary>
/// <param name="Text">At most <see cref="McpToolData.MaxKept"/> characters, without the value of any secret variable.</param>
/// <param name="Length">Characters of the whole answer.</param>
public sealed record McpToolAnswer(DateTimeOffset AtUtc, string Text, int Length, long Milliseconds)
{
    public bool IsCut => Length > Text.Length;
}

/// <summary>
/// Stored data of an MCP Tool card: which tool, what the user typed in its fields (<c>{{name}}</c> as typed) and the last answer.
/// It holds a copy of the tool's own description, so the card can be drawn without the server.
/// </summary>
public sealed record McpToolData
{
    public const int MaxKept = 50_000;
    public const int MaxValue = 200_000;
    public const int DefaultTimeout = 60;
    public const int MaxTimeout = 3600;
    private const int MaxName = 300;
    private const int MaxDescription = 4_000;
    private const int MaxSchema = 200_000;

    /// <summary>In place of a description of parameters that is too long to keep: one field for all of them.</summary>
    private const string AnySchema = """{"type":"object","additionalProperties":true}""";

    public string Server { get; init; } = string.Empty;

    public string Tool { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    /// <summary>The tool's own JSON schema of its parameters.</summary>
    public string Schema { get; init; } = string.Empty;

    /// <summary>The server says that the tool can delete or overwrite something.</summary>
    public bool IsDestructive { get; init; }

    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

    public int TimeoutSeconds { get; init; } = DefaultTimeout;

    public McpToolAnswer? Answer { get; init; }

    public bool HasTool => Tool.Length > 0;

    /// <summary>The card with another tool, or with what its server says of it now. Values stay for fields with the same name.</summary>
    public McpToolData WithTool(McpRemoteToolInfo tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        McpToolData next = Normalize(this with
        {
            Server = tool.Server, Tool = tool.Name, Description = tool.Description, Schema = tool.InputSchemaJson, IsDestructive = tool.IsDestructive,
            Answer = tool.Server == Server && tool.Name == Tool ? Answer : null
        });
        HashSet<string> names = [.. McpToolForm.Read(next.Schema).Select(f => f.Name)];
        return next with { Values = next.Values.Where(v => names.Contains(v.Key)).ToDictionary() };
    }

    /// <summary>Stored text can come from another program or a copy: this gives it valid values.</summary>
    public static McpToolData Normalize(McpToolData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data with
        {
            Server = Cut(data.Server, MaxName),
            Tool = Cut(data.Tool, MaxName),
            Description = Cut(data.Description, MaxDescription),
            Schema = data.Schema is { Length: <= MaxSchema } ? data.Schema : data.Schema is null ? string.Empty : AnySchema,
            Values = (data.Values ?? new Dictionary<string, string>()).Where(v => !string.IsNullOrEmpty(v.Value)).ToDictionary(v => v.Key, v => Cut(v.Value, MaxValue)),
            TimeoutSeconds = Math.Clamp(data.TimeoutSeconds, 1, MaxTimeout),
            Answer = data.Answer is { Text: not null } answer ? answer with { Text = Cut(answer.Text, MaxKept), Length = Math.Max(answer.Length, answer.Text.Length) } : null
        };
    }

    /// <summary>The start of a text, never ending inside a character.</summary>
    internal static string Cut(string? text, int max) =>
        text is null ? string.Empty : text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
}
