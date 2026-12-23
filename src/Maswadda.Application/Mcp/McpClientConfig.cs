using System.Text.Json;
using System.Text.Json.Nodes;
using Maswadda.Application.Models;

namespace Maswadda.Application.Mcp;

/// <summary>
/// The "mcpServers" JSON both ways: what a client pastes to reach Maswadda's server (Claude Code's .mcp.json, or any
/// stdio client through Maswadda.McpBridge), and reading such a file to add external servers to the hub.
/// </summary>
public static class McpClientConfig
{
    public const string ServerKey = "maswadda";
    public const string TokenVariable = "MASWADDA_MCP_TOKEN";
    public const string PipeVariable = "MASWADDA_MCP_PIPE";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Claude Code's .mcp.json entry for the streamable HTTP endpoint.</summary>
    public static string ForClaudeCode(string httpEndpoint, string token) =>
        Wrap(new JsonObject
        {
            ["type"] = "http",
            ["url"] = httpEndpoint,
            ["headers"] = new JsonObject { ["Authorization"] = $"Bearer {token}" }
        });

    /// <summary>A generic stdio client's entry: it starts the bridge, which relays to the running app over a named pipe.</summary>
    public static string ForStdioClient(string bridgeCommand, IReadOnlyList<string> bridgeArguments, string pipeName, string token) =>
        Wrap(new JsonObject
        {
            ["type"] = "stdio",
            ["command"] = bridgeCommand,
            ["args"] = new JsonArray([.. bridgeArguments.Select(a => (JsonNode)a)]),
            ["env"] = new JsonObject { [TokenVariable] = token, [PipeVariable] = pipeName }
        });

    /// <summary>Reads servers from {"mcpServers": {...}} (Claude Code, Claude Desktop, VS Code style) or a JSON array.</summary>
    public static IReadOnlyList<McpExternalServerSettings> ParseServers(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Not valid JSON: {ex.Message}", ex);
        }

        var servers = new List<McpExternalServerSettings>();
        JsonNode? map = root is JsonObject obj ? obj["mcpServers"] ?? obj["servers"] ?? obj : root;
        if (map is JsonObject named)
        {
            foreach ((string name, JsonNode? node) in named)
            {
                if (node is JsonObject entry && Read(name, entry) is { } server)
                {
                    servers.Add(server);
                }
            }
        }
        else if (map is JsonArray list)
        {
            foreach (JsonObject entry in list.OfType<JsonObject>())
            {
                if (Read((string?)entry["name"] ?? $"server{servers.Count + 1}", entry) is { } server)
                {
                    servers.Add(server);
                }
            }
        }

        return servers;
    }

    /// <summary>A safe, unique short name ("name:tool" keys must not collide).</summary>
    public static string UniqueName(string wanted, IEnumerable<string> taken)
    {
        string clean = new([.. (string.IsNullOrWhiteSpace(wanted) ? "server" : wanted.Trim()).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')]);
        HashSet<string> used = new(taken, StringComparer.OrdinalIgnoreCase);
        string name = clean;
        for (int i = 2; used.Contains(name); i++)
        {
            name = $"{clean}-{i}";
        }

        return name;
    }

    private static McpExternalServerSettings? Read(string name, JsonObject entry)
    {
        string? url = (string?)entry["url"] ?? (string?)entry["endpoint"] ?? (string?)entry["serverUrl"];
        if (!string.IsNullOrWhiteSpace(url))
        {
            string? token = (string?)entry["token"] ?? (string?)entry["bearerToken"];
            if (token is null && entry["headers"] is JsonObject headers && (string?)headers["Authorization"] is { } auth
                && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                token = auth["Bearer ".Length..].Trim();
            }

            return new McpExternalServerSettings { Name = name, Transport = McpExternalTransport.Http, Url = url.Trim(), BearerToken = token };
        }

        string? command = (string?)entry["command"];
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        List<string> args = entry["args"] is JsonArray a ? [.. a.Select(x => (string?)x).Where(x => x is not null).Select(x => x!)] : [];
        Dictionary<string, string> env = entry["env"] is JsonObject e
            ? e.Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => p.Value!.ToString())
            : [];
        return new McpExternalServerSettings { Name = name, Transport = McpExternalTransport.Stdio, Command = command.Trim(), Arguments = args, Environment = env };
    }

    private static string Wrap(JsonObject server) =>
        new JsonObject { ["mcpServers"] = new JsonObject { [ServerKey] = server } }.ToJsonString(Indented);
}
