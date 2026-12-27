using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;

namespace Maswadda.Application.RequestChains;

/// <summary>Where a kept value comes from.</summary>
public enum ChainSource
{
    Body = 0,
    Header = 1,
    Status = 2
}

/// <summary>A part of an answer that later steps use as {{name}}. The value itself is never stored, only where it is.</summary>
public sealed record ChainKeep
{
    public string Name { get; init; } = string.Empty;

    public ChainSource From { get; init; }

    /// <summary>The path of a value in the body ($.data.accessToken) or the name of a header.</summary>
    public string Path { get; init; } = string.Empty;
}

/// <summary>One request of a chain: an API Request card of the pad, or one written in the chain itself.</summary>
public sealed record ChainStep
{
    public string Id { get; init; } = ApiRow.NewId();

    public string Name { get; init; } = string.Empty;

    public bool On { get; init; } = true;

    /// <summary>The API Request card of this pad that is sent, as it is at that moment.</summary>
    public Guid? Card { get; init; }

    /// <summary>The request written in the chain; null for a step that is a card.</summary>
    public ApiRequestData? Request { get; init; }

    public IReadOnlyList<ChainKeep> Keep { get; init; } = [];

    /// <summary>"200", "2xx", "200-204" or several of them; empty for everything below 400.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>A value of the answer that must be there; empty for no such check.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>What the value at <see cref="Path"/> must be; empty when any will do.</summary>
    public string Value { get; init; } = string.Empty;

    /// <summary>The most time the answer may take; 0 for no such check.</summary>
    public int Milliseconds { get; init; }

    /// <summary>The next step runs also when this one failed.</summary>
    public bool GoesOn { get; init; }

    /// <summary>Asks again until the checks pass and every kept value is there. Only for requests that change nothing.</summary>
    public bool AsksAgain { get; init; }

    public int Tries { get; init; } = 10;

    public int EverySeconds { get; init; } = 2;
}

/// <summary>Stored data of a Request Chain card. It never holds a kept value, a token or an answer.</summary>
public sealed record ChainData
{
    public IReadOnlyList<ChainStep> Steps { get; init; } = [];

    /// <summary>Names in the first line and one run in each line below, as CSV or as copied from a sheet; empty for one run.</summary>
    public string Table { get; init; } = string.Empty;
}

/// <summary>The rows of a chain's table.</summary>
public sealed record ChainTable(IReadOnlyList<string> Names, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    public static ChainTable None { get; } = new([], []);

    public static ChainTable Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return None;
        }

        List<IReadOnlyList<string>> lines = [.. DelimitedTextParser.Parse(text.Trim('\r', '\n')).Where(l => l.Any(c => !string.IsNullOrWhiteSpace(c)))];
        return lines.Count == 0 ? None : new ChainTable([.. lines[0].Select(n => n.Trim())], [.. lines.Skip(1).Take(ChainRules.MaxRows)]);
    }

    /// <summary>Why it can't be used, for the user; null when it can.</summary>
    public string? Problem()
    {
        if (Names.FirstOrDefault(n => !VariableSyntax.IsName(n)) is { } bad)
        {
            return $"“{bad}” can't be a name in the table: a name starts with a letter and has only letters, digits, \"_\", \"-\" and \".\".";
        }

        return Names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice ? $"“{twice.Key}” is twice in the table."
            : Names.Count > 0 && Rows.Count == 0 ? "The table has names and no row." : null;
    }
}

/// <summary>The limits of a chain and the shape its stored data must have.</summary>
public static class ChainRules
{
    public const int MaxSteps = 30;
    public const int MaxRows = 100;
    public const int MaxTries = 100;
    public const int MaxEverySeconds = 60;
    public const int MaxKeep = 20;
    public const int MaxTable = 50_000;
    public const int MaxMilliseconds = 600_000;
    private const int MaxLine = 500;

    /// <summary>The whole run with all its rows and tries.</summary>
    public static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(30);

    /// <summary>A request that only reads, so it may be sent again and again.</summary>
    public static bool ChangesNothing(string method) => method is "GET" or "HEAD" or "OPTIONS";

    /// <summary>How often a step sends its request at most, redirects aside.</summary>
    public static int TriesOf(ChainStep step, string method)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.AsksAgain && ChangesNothing(method) ? step.Tries : 1;
    }

    /// <summary>The most requests of one whole run: every step that is on, with all its tries, for each row of the table. Redirects come on top.</summary>
    /// <param name="methodOf">The method of a step that is a card.</param>
    public static int MostRequests(ChainData data, Func<Guid, string> methodOf)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(methodOf);
        return Math.Max(1, ChainTable.Read(data.Table).Rows.Count) * data.Steps.Where(s => s.On).Sum(s => TriesOf(s, s.Card is { } card ? methodOf(card) : s.Request?.Method ?? "GET"));
    }

    /// <summary>"data.token" and "$.data.token" are the same place.</summary>
    public static string FullPath(string? path)
    {
        string text = (path ?? string.Empty).Trim();
        return text.Length == 0 || text[0] == '$' ? text : text[0] == '[' ? "$" + text : "$." + text;
    }

    /// <summary>The path as a person writes it.</summary>
    public static string ShortPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path.StartsWith("$[", StringComparison.Ordinal) ? path[1..] : path;
    }

    /// <summary>Stored text can come from an old version, an agent or a copy: this gives it valid values and drops every secret in it.</summary>
    public static ChainData Normalize(ChainData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        HashSet<string> ids = [];
        return new ChainData
        {
            Table = WithoutSecrets(Cut(data.Table, MaxTable)),
            Steps = [.. (data.Steps ?? []).Where(s => s is not null).Take(MaxSteps).Select(s => s with
            {
                Id = s.Id is { Length: > 0 and <= 32 } id && id.All(char.IsAsciiLetterOrDigit) && ids.Add(id) ? id : ApiRow.NewId(),
                Name = Cut(s.Name, 200).ReplaceLineEndings(" "),
                Request = s.Card is null ? ApiRequestRules.Normalize(s.Request ?? new ApiRequestData()) with { KeepAnswer = false } : null,
                Keep = [.. (s.Keep ?? []).Where(k => k is not null && VariableSyntax.IsName(k.Name)).DistinctBy(k => k.Name, StringComparer.OrdinalIgnoreCase).Take(MaxKeep).Select(k => k with
                {
                    From = Enum.IsDefined(k.From) ? k.From : ChainSource.Body,
                    Path = k.From == ChainSource.Body ? FullPath(Cut(k.Path, MaxLine)) : Cut(k.Path, MaxLine).Trim()
                })],
                Status = Cut(s.Status, 100).Trim(),
                Path = FullPath(Cut(s.Path, MaxLine)),
                Value = Cut(s.Value, 2_000),
                Milliseconds = Math.Clamp(s.Milliseconds, 0, MaxMilliseconds),
                Tries = Math.Clamp(s.Tries, 1, MaxTries),
                EverySeconds = Math.Clamp(s.EverySeconds, 1, MaxEverySeconds)
            })]
        };
    }

    /// <summary>A column called "password" is kept only where a cell names a variable: the table is stored as plain text.</summary>
    private static string WithoutSecrets(string text)
    {
        ChainTable table = ChainTable.Read(text);
        bool[] isSecret = [.. table.Names.Select(ApiRequestRules.IsSecretName)];
        if (!isSecret.Any(s => s) || !table.Rows.Any(r => r.Where((cell, i) => IsWritten(cell, i)).Any()))
        {
            return text;
        }

        return DelimitedTextParser.Write([table.Names, .. table.Rows.Select(r => (IReadOnlyList<string>)[.. r.Select((cell, i) => IsWritten(cell, i) ? string.Empty : cell)])]);

        bool IsWritten(string cell, int column) => column < isSecret.Length && isSecret[column] && VariableSyntax.Replace(cell, _ => string.Empty).Trim().Length > 0;
    }

    private static string Cut(string? text, int max) => text is null ? string.Empty : text.Length <= max ? text : text[..max];
}
