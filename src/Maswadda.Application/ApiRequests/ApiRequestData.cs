namespace Maswadda.Application.ApiRequests;

public enum ApiBodyKind
{
    None = 0,
    Json = 1,
    Text = 2,
    Form = 3
}

public enum ApiSignIn
{
    None = 0,
    Bearer = 1,
    Basic = 2,
    ApiKey = 3
}

/// <summary>A header, query value or form field. A secret row has no value here, only in <see cref="IApiSecretStore"/>.</summary>
public sealed record ApiRow
{
    public string Id { get; init; } = NewId();

    public string Name { get; init; } = string.Empty;

    public string Value { get; init; } = string.Empty;

    public bool On { get; init; } = true;

    public bool Secret { get; init; }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
}

/// <summary>Stored data of an API Request card. It never holds a token, a password, a key or an answer.</summary>
public sealed record ApiRequestData
{
    public const int DefaultTimeout = 30;

    public string Method { get; init; } = "GET";

    /// <summary>The address without its query, which is in <see cref="Query"/>.</summary>
    public string Address { get; init; } = string.Empty;

    public IReadOnlyList<ApiRow> Query { get; init; } = [];

    public IReadOnlyList<ApiRow> Headers { get; init; } = [];

    public ApiBodyKind BodyKind { get; init; }

    public string Body { get; init; } = string.Empty;

    public IReadOnlyList<ApiRow> Form { get; init; } = [];

    public ApiSignIn SignIn { get; init; }

    public string User { get; init; } = string.Empty;

    public string KeyHeader { get; init; } = ApiRequestRules.DefaultKeyHeader;

    public int TimeoutSeconds { get; init; } = DefaultTimeout;

    public bool AcceptLocalCertificate { get; init; }

    public bool KeepAnswer { get; init; }
}
