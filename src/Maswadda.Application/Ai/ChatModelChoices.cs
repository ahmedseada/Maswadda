using System.Text.Json;
using System.Text.Json.Serialization;
using Maswadda.Application.Models;

namespace Maswadda.Application.Ai;

/// <summary>How a chat loads its model. A null part is left to Idrak.</summary>
/// <param name="Weights">The name of an Idrak format, such as q4_k; null keeps the weights as they are stored.</param>
/// <param name="Context">The tokens the chat may use.</param>
/// <param name="Placement">The name of one of Idrak's weight placements.</param>
public sealed record ChatLoadSettings(string? Weights = null, int? Context = null, string? Placement = null)
{
    [JsonIgnore]
    public bool IsDefault => this == new ChatLoadSettings();
}

/// <summary>How a chat's model answers. A null part keeps the value the chat was measured with.</summary>
public sealed record ChatAnswerSettings
{
    public float? Temperature { get; init; }

    public float? TopP { get; init; }

    public int? TopK { get; init; }

    /// <summary>The most tokens of one answer.</summary>
    public int? LongestAnswer { get; init; }

    public float? RepeatPenalty { get; init; }

    public int? Seed { get; init; }

    [JsonIgnore]
    public bool IsDefault => this == new ChatAnswerSettings();
}

/// <summary>What the user chose for one model. The agent's answers are apart: its own values were measured with tools.</summary>
public sealed record ChatModelSettings
{
    public ChatLoadSettings Load { get; init; } = new();

    public ChatAnswerSettings Answers { get; init; } = new();

    public ChatAnswerSettings AgentAnswers { get; init; } = new();

    [JsonIgnore]
    public bool IsDefault => Load.IsDefault && Answers.IsDefault && AgentAnswers.IsDefault;
}

/// <summary>The choices of <see cref="AppSettings.ChatModelChoices"/>, by the path of the model. Only what differs from the defaults is kept.</summary>
public static class ChatModelChoices
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static ChatModelSettings Of(AppSettings settings, string? modelPath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return modelPath is null || settings.ChatModelChoices is null
            ? new ChatModelSettings()
            : Read(settings).FirstOrDefault(c => ModelSlotBindings.SamePath(c.Key, modelPath)).Value ?? new ChatModelSettings();
    }

    public static AppSettings With(AppSettings settings, string modelPath, ChatModelSettings chosen)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentNullException.ThrowIfNull(chosen);
        var all = Read(settings).Where(c => !ModelSlotBindings.SamePath(c.Key, modelPath)).ToDictionary(c => c.Key, c => c.Value);
        if (!chosen.IsDefault)
        {
            all[modelPath] = chosen;
        }

        return settings with { ChatModelChoices = all.Count == 0 ? null : JsonSerializer.Serialize(all, Json) };
    }

    private static Dictionary<string, ChatModelSettings> Read(AppSettings settings)
    {
        try
        {
            return settings.ChatModelChoices is { Length: > 0 } json ? JsonSerializer.Deserialize<Dictionary<string, ChatModelSettings>>(json, Json) ?? [] : [];
        }
        catch (JsonException)
        {
            return []; // a damaged file must not stop the chat
        }
    }
}
