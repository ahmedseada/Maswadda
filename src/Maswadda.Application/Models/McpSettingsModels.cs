namespace Maswadda.Application.Models;

/// <summary>How Maswadda reaches an external MCP server.</summary>
public enum McpExternalTransport
{
    Stdio = 0,
    Http = 1
}

/// <summary>An external MCP server the user added to the client hub (persisted in <see cref="AppSettings.McpExternalServers"/>).</summary>
public sealed record McpExternalServerSettings
{
    /// <summary>Unique short name; its tools are listed as "name:tool".</summary>
    public string Name { get; init; } = "server";

    public McpExternalTransport Transport { get; init; } = McpExternalTransport.Stdio;

    /// <summary>Stdio: the program to start (for example npx or uvx).</summary>
    public string? Command { get; init; }

    /// <summary>Stdio: its arguments.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>Stdio: extra environment variables.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Http: the streamable HTTP endpoint.</summary>
    public string? Url { get; init; }

    /// <summary>Http: the bearer token sent with each request, if any.</summary>
    public string? BearerToken { get; init; }

    public string Describe() => Transport == McpExternalTransport.Http
        ? Url ?? "(no URL)"
        : string.Join(' ', new[] { Command ?? "(no command)" }.Concat(Arguments));
}

/// <summary>Reads and writes the external server list kept as JSON in <see cref="AppSettings.McpExternalServersJson"/>.</summary>
public static class McpExternalServerJson
{
    private static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static IReadOnlyList<McpExternalServerSettings> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<McpExternalServerSettings>>(json, Options) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>The list as JSON; null for an empty list, so default settings stay equal to themselves after a round trip.</summary>
    public static string? Write(IReadOnlyList<McpExternalServerSettings>? servers) =>
        servers is null || servers.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(servers, Options);
}
