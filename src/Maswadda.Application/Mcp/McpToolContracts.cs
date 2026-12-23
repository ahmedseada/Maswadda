using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Maswadda.Application.Mcp;

/// <summary>Whether a tool only reads Maswadda's data or changes it (write tools pass the session guard's confirmation).</summary>
public enum McpToolAccess
{
    Read = 0,
    Write = 1
}

/// <summary>Who started a tool call: an external MCP client, or the user inside Maswadda (no confirmation needed).</summary>
public enum McpCallOrigin
{
    McpClient = 0,
    InApp = 1
}

/// <summary>Context of one tool call.</summary>
public sealed record McpCallContext(McpCallOrigin Origin, string? ClientName = null)
{
    public static McpCallContext External { get; } = new(McpCallOrigin.McpClient);
    public static McpCallContext InApp { get; } = new(McpCallOrigin.InApp, "Maswadda");
}

/// <summary>Uniform error codes every tool returns (serialized in snake_case).</summary>
public enum McpToolErrorCode
{
    InvalidArguments = 0,
    NotFound = 1,
    PermissionDenied = 2,
    Unavailable = 3,
    Timeout = 4,
    Cancelled = 5,
    Failed = 6,
    Internal = 7
}

/// <summary>Thrown by a tool to fail its call with a code and a message the client can act on.</summary>
public sealed class McpToolException(McpToolErrorCode code, string message) : Exception(message)
{
    public McpToolErrorCode Code { get; } = code;

    public static McpToolException NotFound(string message) => new(McpToolErrorCode.NotFound, message);
    public static McpToolException Invalid(string message) => new(McpToolErrorCode.InvalidArguments, message);
    public static McpToolException Unavailable(string message) => new(McpToolErrorCode.Unavailable, message);
    public static McpToolException Failed(string message) => new(McpToolErrorCode.Failed, message);
}

/// <summary>The outcome of one tool call: JSON (or plain) text, or a uniform error object.</summary>
public sealed record McpToolResult(bool IsError, string Content, McpToolErrorCode? ErrorCode = null)
{
    public static McpToolResult Success(object? value) => new(false, McpJson.ToText(value));

    public static McpToolResult Failure(McpToolErrorCode code, string message) =>
        new(true, new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = McpJson.CodeOf(code),
                ["message"] = message
            }
        }.ToJsonString(), code);

    /// <summary>The error message of a failed result (the content itself for a success).</summary>
    public string Message
    {
        get
        {
            if (!IsError)
            {
                return Content;
            }

            try
            {
                return JsonNode.Parse(Content)?["error"]?["message"]?.GetValue<string>() ?? Content;
            }
            catch (JsonException)
            {
                return Content;
            }
        }
    }
}

/// <summary>A tool Maswadda serves over MCP (and can run in-app). Implement it by extending <see cref="McpTool{TArgs}"/>.</summary>
public interface IMcpTool
{
    string Name { get; }
    string Description { get; }
    McpToolAccess Access { get; }

    /// <summary>A fresh copy of the JSON schema of the tool's arguments.</summary>
    JsonObject InputSchema { get; }

    Task<McpToolResult> InvokeAsync(JsonObject? arguments, McpCallContext context, CancellationToken ct = default);
}

/// <summary>Arguments of a tool that takes none.</summary>
public sealed class McpNoArguments
{
}

/// <summary>The single JSON configuration for MCP tool arguments and results: snake_case names, enums as snake_case strings.</summary>
public static class McpJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    public static string ToText(object? value) => value switch
    {
        null => "{}",
        string text => text,
        JsonNode node => node.ToJsonString(),
        _ => JsonSerializer.Serialize(value, value.GetType(), Options)
    };

    public static string CodeOf(McpToolErrorCode code) => JsonNamingPolicy.SnakeCaseLower.ConvertName(code.ToString());

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        options.MakeReadOnly();
        return options;
    }
}
