namespace Maswadda.Application.ApiRequests;

/// <summary>What counts as secret, and the shape stored requests must have.</summary>
public static class ApiRequestRules
{
    public const string DefaultKeyHeader = "X-Api-Key";
    public const int MaxTimeout = 600;
    public const int MaxText = 200_000;
    private const int MaxLine = 8_000;
    private const int MaxRows = 200;

    /// <summary>Keys of the sign-in values in <see cref="IApiSecretStore"/>.</summary>
    public const string TokenKey = "token";
    public const string PasswordKey = "password";
    public const string ApiKeyKey = "apiKey";

    /// <summary>Key of the kept answer, which can hold private data as well.</summary>
    public const string AnswerKey = "answer";

    private static readonly string[] SecretParts =
        ["authorization", "authentication", "apikey", "token", "secret", "password", "passwd", "cookie", "credential", "signature", "session", "accesskey", "privatekey", "subscriptionkey"];

    private static readonly string[] SecretNames = ["auth", "xauth", "key", "sig", "pwd", "pass"];

    public static IReadOnlyList<string> Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    public static string RowKey(string rowId) => "row." + rowId;

    /// <summary>True for names like Authorization, Cookie, X-Api-Key or access_token.</summary>
    public static bool IsSecretName(string? name)
    {
        string plain = string.Concat((name ?? string.Empty).Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return SecretNames.Contains(plain) || SecretParts.Any(p => plain.Contains(p, StringComparison.Ordinal));
    }

    /// <summary>Takes the query and a "user:password@" out of an address, so that they get their own, protected places.</summary>
    public static (string Address, IReadOnlyList<ApiRow> Query, string? User, string? Password) SplitAddress(string? address)
    {
        string text = (address ?? string.Empty).Trim();
        int hash = text.IndexOf('#', StringComparison.Ordinal);
        text = hash < 0 ? text : text[..hash];
        IReadOnlyList<ApiRow> query = [];
        int mark = text.IndexOf('?', StringComparison.Ordinal);
        if (mark >= 0)
        {
            query = SplitPairs(text[(mark + 1)..]);
            text = text[..mark];
        }

        int start = text.IndexOf("://", StringComparison.Ordinal) is var i and >= 0 ? i + 3 : 0;
        int end = text.IndexOf('/', start) is var slash and >= 0 ? slash : text.Length;
        int at = text.LastIndexOf('@', end - 1, end - start);
        if (at < 0)
        {
            return (text, query, null, null);
        }

        string[] signIn = text[start..at].Split(':', 2);
        return (text[..start] + text[(at + 1)..], query, Uri.UnescapeDataString(signIn[0]), signIn.Length == 2 ? Uri.UnescapeDataString(signIn[1]) : null);
    }

    /// <summary>Reads "a=1&amp;b=2" into rows. Secret values are still in them: the caller must move them to the store.</summary>
    public static IReadOnlyList<ApiRow> SplitPairs(string text) =>
        [.. text.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair =>
        {
            string[] parts = pair.Split('=', 2);
            return new ApiRow { Name = Decode(parts[0]), Value = parts.Length == 2 ? Decode(parts[1]) : string.Empty };
        })];

    /// <summary>Stored text can come from an old version, another program or a copy: this gives it valid values and drops every secret in it.</summary>
    public static ApiRequestData Normalize(ApiRequestData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        (string address, IReadOnlyList<ApiRow> query, _, _) = SplitAddress(data.Address);
        string method = (data.Method ?? string.Empty).Trim().ToUpperInvariant();
        return data with
        {
            Method = Methods.Contains(method) ? method : "GET",
            Address = Cut(address, MaxLine),
            Query = Rows([.. data.Query ?? [], .. query]),
            Headers = Rows(data.Headers),
            Form = Rows(data.Form),
            BodyKind = Enum.IsDefined(data.BodyKind) ? data.BodyKind : ApiBodyKind.None,
            Body = Cut(data.Body, MaxText),
            SignIn = Enum.IsDefined(data.SignIn) ? data.SignIn : ApiSignIn.None,
            User = Cut(data.User, MaxLine),
            KeyHeader = string.IsNullOrWhiteSpace(data.KeyHeader) ? DefaultKeyHeader : Cut(data.KeyHeader.Trim(), MaxLine),
            TimeoutSeconds = Math.Clamp(data.TimeoutSeconds, 1, MaxTimeout)
        };
    }

    private static IReadOnlyList<ApiRow> Rows(IReadOnlyList<ApiRow>? rows)
    {
        HashSet<string> ids = [];
        return [.. (rows ?? []).Where(r => r is not null).Take(MaxRows).Select(r =>
        {
            bool secret = IsSecretName(r.Name);
            string id = r.Id is { Length: > 0 and <= 32 } given && given.All(char.IsAsciiLetterOrDigit) && ids.Add(given) ? given : ApiRow.NewId();
            return r with { Id = id, Name = Cut(r.Name, MaxLine), Secret = secret, Value = secret ? string.Empty : Cut(r.Value, MaxText) };
        })];
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

    private static string Cut(string? text, int max) => text is null ? string.Empty : text.Length <= max ? text : text[..max];
}
