using Maswadda.Application.Ports;

namespace Maswadda.Application.Services.Extras;

/// <summary>Arguments of the <c>maswadda_text_utils</c> MCP tool (S-G3).</summary>
/// <param name="Operation">json_repair, fuzzy_locate, romanize or normalize.</param>
/// <param name="Text">The text to work on (at most <see cref="TextUtilsTool.MaxTextLength"/> characters).</param>
/// <param name="Query">fuzzy_locate: the phrase or quote to find.</param>
/// <param name="MaxErrorRate">fuzzy_locate: the share of letters that may differ (default 0.25).</param>
/// <param name="Indent">json_repair: indent the result (default true).</param>
/// <param name="Aggressive">normalize: also remove tatweel and bidi marks and fix line ends.</param>
public sealed record TextUtilsToolArgs(
    string Operation,
    string Text,
    string? Query = null,
    double? MaxErrorRate = null,
    bool Indent = true,
    bool Aggressive = false);

/// <summary>The <c>maswadda_text_utils</c> result: <see cref="Ok"/> with the fields of the operation, or an error.</summary>
public sealed record TextUtilsToolResult(
    bool Ok,
    string Operation,
    string? Text = null,
    int? Start = null,
    int? Length = null,
    string? Match = null,
    string? MatchKind = null,
    bool? Changed = null,
    string? Summary = null,
    string? Error = null);

/// <summary>
/// The operations of the <c>maswadda_text_utils</c> MCP tool (S-G3), typed and model-free. The MCP tool base (agent E)
/// wraps <see cref="Run"/>: it owns the JSON schema, validation, session guard, telemetry and error envelope.
/// </summary>
public sealed class TextUtilsTool
{
    public const string ToolName = "maswadda_text_utils";

    public const string ToolDescription =
        "Text utilities for board text, all local and model-free: json_repair (fix broken JSON), fuzzy_locate (find a phrase "
        + "or quote with typos, Arabic-aware, romanized Arabic accepted), romanize (Arabic to Latin letters) and normalize "
        + "(remove invisible characters, odd spaces and control characters; compose letters).";

    /// <summary>The longest text accepted (1 MiB of characters).</summary>
    public const int MaxTextLength = 1 << 20;

    public static IReadOnlyList<string> Operations { get; } = ["json_repair", "fuzzy_locate", "romanize", "normalize"];

    private readonly ITextSearchMatcherPort _matcher;
    private readonly IJsonRepairPort _json;
    private readonly ITextCleanerPort _cleaner;

    public TextUtilsTool(ITextSearchMatcherPort matcher, IJsonRepairPort json, ITextCleanerPort cleaner)
    {
        _matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
        _json = json ?? throw new ArgumentNullException(nameof(json));
        _cleaner = cleaner ?? throw new ArgumentNullException(nameof(cleaner));
    }

    public TextUtilsToolResult Run(TextUtilsToolArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string operation = (args.Operation ?? string.Empty).Trim().ToLowerInvariant();
        if (args.Text is null)
        {
            return Fail(operation, "'text' is required.");
        }

        if (args.Text.Length > MaxTextLength)
        {
            return Fail(operation, $"'text' is longer than {MaxTextLength:N0} characters.");
        }

        switch (operation)
        {
            case "json_repair":
            {
                JsonRepairOutcome outcome = _json.Repair(args.Text, args.Indent);
                return outcome.IsValid
                    ? new TextUtilsToolResult(true, operation, Text: outcome.Text, Changed: outcome.WasRepaired,
                        Summary: outcome.WasRepaired ? "Repaired" : "Already valid JSON")
                    : Fail(operation, outcome.Error ?? "The text could not be repaired into JSON.");
            }

            case "fuzzy_locate":
            {
                if (string.IsNullOrWhiteSpace(args.Query))
                {
                    return Fail(operation, "'query' is required for fuzzy_locate.");
                }

                var options = new TextSearchOptions(MaxErrorRate: Math.Clamp(args.MaxErrorRate ?? 0.25, 0, 0.5));
                TextSearchHit? hit = _matcher.Find(args.Query, args.Text, 0, options);
                return hit is null
                    ? new TextUtilsToolResult(true, operation, Summary: "Not found")
                    : new TextUtilsToolResult(true, operation, Start: hit.Start, Length: hit.Length,
                        Match: args.Text.Substring(hit.Start, hit.Length), MatchKind: hit.Kind.ToString().ToLowerInvariant(),
                        Summary: hit.Kind == TextSearchMatchKind.Fuzzy ? $"Found with {hit.Distance} difference(s)" : "Found");
            }

            case "romanize":
            {
                string? romanized = _matcher.Romanize(args.Text);
                return new TextUtilsToolResult(true, operation, Text: romanized ?? args.Text, Changed: romanized is not null,
                    Summary: romanized is null ? "No Arabic letters to romanize" : "Romanized");
            }

            case "normalize":
            {
                TextCleanResult cleaned = _cleaner.Clean(args.Text, args.Aggressive ? TextCleanOptions.All : TextCleanOptions.Default);
                return new TextUtilsToolResult(true, operation, Text: cleaned.Text, Changed: cleaned.Changed, Summary: cleaned.Describe());
            }

            default:
                return Fail(operation, $"Unknown operation '{args.Operation}'. Use one of: {string.Join(", ", Operations)}.");
        }
    }

    private static TextUtilsToolResult Fail(string operation, string error) => new(false, operation, Error: error);
}
