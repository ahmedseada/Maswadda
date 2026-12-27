using System.Text.RegularExpressions;
using Maswadda.Application.Calendar;
using Maswadda.Application.Databases;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Database card: where it reads, its query and its limits. No password and no results.</summary>
public sealed record DatabaseElementData
{
    public DatabaseConnection Connection { get; init; } = new();

    public string Query { get; init; } = string.Empty;

    public int MaxRows { get; init; } = DatabaseLimits.DefaultRows;

    public int TimeoutSeconds { get; init; } = DatabaseLimits.DefaultSeconds;

    /// <summary>The last question of "Ask".</summary>
    public string Question { get; init; } = string.Empty;

    /// <summary>The model chosen on the card; null for the one from Settings.</summary>
    public string? ModelPath { get; init; }

    public string? ModelName { get; init; }
}

/// <summary>Core of the Database card. Its texts are the query only, so copies and search never show the connection.</summary>
public sealed partial class DatabaseElementCore : ElementCoreBase<DatabaseElementData>
{
    private const int MaxName = 300;
    private const int MaxPath = 1_000;

    public DatabaseElementCore(DatabaseElementData? data = null)
        : base(data ?? new DatabaseElementData())
    {
        SetConnection(Data.Connection);
        SetQuery(Data.Query);
        SetLimits(Data.MaxRows, Data.TimeoutSeconds);
        SetQuestion(Data.Question);
    }

    /// <summary>Loads stored content; text that is not a card's data is taken as the query.</summary>
    public static DatabaseElementCore Load(string? stored) =>
        new(LoadData(stored, () => new DatabaseElementData(), text => new DatabaseElementData { Query = text }));

    public DatabaseLimits Limits => DatabaseLimits.Create(Data.MaxRows, Data.TimeoutSeconds);

    public void SetConnection(DatabaseConnection? connection) => Data = Data with { Connection = Clean(connection ?? new DatabaseConnection()) };

    public void SetQuery(string? query) => Data = Data with { Query = query is { Length: > ReadOnlySql.MaxLength } ? query[..ReadOnlySql.MaxLength] : query ?? string.Empty };

    public void SetQuestion(string? question) => Data = Data with { Question = OneLine(question) };

    public void SetModel(string? path, string? name) => Data = Data with { ModelPath = path, ModelName = path is null ? null : name };

    public void SetLimits(int maxRows, int seconds)
    {
        DatabaseLimits limits = DatabaseLimits.Create(maxRows, seconds);
        Data = Data with { MaxRows = limits.MaxRows, TimeoutSeconds = (int)limits.Timeout.TotalSeconds };
    }

    // A space at the end stays: the next word is still being typed.
    private static string OneLine(string? text)
    {
        string line = (text ?? string.Empty).ReplaceLineEndings(" ");
        return line.Length > AskDatabasePrompt.MaxQuestion ? line[..AskDatabasePrompt.MaxQuestion] : line;
    }

    /// <summary>
    /// One line each, a limited length, and nothing that looks like a whole connection string: someone who pastes one into
    /// the server box would otherwise store its password in the card.
    /// </summary>
    public static DatabaseConnection Clean(DatabaseConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        string server = Part(connection.Server, MaxName);
        return connection with
        {
            Kind = Enum.IsDefined(connection.Kind) ? connection.Kind : DatabaseKind.SqlServer,
            Server = server.AsSpan().ContainsAny(';', '=') ? string.Empty : server,
            Database = Part(connection.Database, MaxName),
            User = Part(connection.User, MaxName),
            FilePath = Part(connection.FilePath, MaxPath)
        };
    }

    public override string ToPlainText() => Data.Query;

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + MarkdownBlocks.Fence(Data.Query, "sql");

    private static string Part(string? text, int max)
    {
        string clean = OutsideText.Clean(text, max);
        return PasswordPart().IsMatch(clean) ? string.Empty : clean;
    }

    [GeneratedRegex(@"\b(password|pwd)\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordPart();
}
