namespace Maswadda.Application.ApiRequests;

/// <summary>A header that is ready to send. A class, so no log or message can print its value by accident.</summary>
public sealed class ApiHeader(string name, string value, bool isSecret = false)
{
    public string Name { get; } = name;

    public string Value { get; } = value;

    /// <summary>Never sent to another server than the one the user typed.</summary>
    public bool IsSecret { get; } = isSecret;
}

/// <summary>One request with its variables and secrets filled in. It lives only while the request runs.</summary>
public sealed class ApiCall
{
    public required string Method { get; init; }

    public required Uri Address { get; init; }

    /// <summary>A secret variable is in <see cref="Address"/>: no message may name it.</summary>
    public bool IsAddressSecret { get; init; }

    public IReadOnlyList<ApiHeader> Headers { get; init; } = [];

    public string? Body { get; init; }

    public string? ContentType { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(ApiRequestData.DefaultTimeout);

    /// <summary>Has an effect only for addresses on this computer.</summary>
    public bool AcceptLocalCertificate { get; init; }

    /// <summary>False to get the redirect itself as the answer. With a Host header of another name, following could leave this computer.</summary>
    public bool FollowsRedirects { get; init; } = true;
}

public sealed record ApiAnswerHeader(string Name, string Value);

/// <summary>What the server answered. <see cref="Body"/> is null when it is not text.</summary>
public sealed record ApiAnswer
{
    public int Status { get; init; }

    public string Reason { get; init; } = string.Empty;

    public long Milliseconds { get; init; }

    /// <summary>Bytes of the body; null when the server did not say and the body was not read to its end.</summary>
    public long? Size { get; init; }

    public string MediaType { get; init; } = string.Empty;

    public IReadOnlyList<ApiAnswerHeader> Headers { get; init; } = [];

    public string? Body { get; init; }

    public bool IsJson { get; init; }

    /// <summary>The body was longer than the limit; the rest was not read.</summary>
    public bool IsCut { get; init; }

    /// <summary>What happened with a redirect; empty without one.</summary>
    public string Note { get; init; } = string.Empty;
}

/// <summary>Sends one request over HTTP. It keeps no cookies and logs nothing.</summary>
public interface IApiRequestPort
{
    /// <exception cref="ApiRequestException">No answer; the message is for the user and holds no secret.</exception>
    /// <exception cref="OperationCanceledException">The user cancelled.</exception>
    Task<ApiAnswer> SendAsync(ApiCall call, CancellationToken ct = default);
}

/// <summary>
/// Private values of API Request cards, encrypted for the Windows user and kept apart from the cards, so copies, exports,
/// search and MCP never meet them.
/// </summary>
public interface IApiSecretStore
{
    IReadOnlyCollection<string> Keys(Guid cardId);

    /// <summary>The value, or null when there is none or this Windows user can't decrypt it.</summary>
    string? Get(Guid cardId, string key);

    /// <summary>Encrypts and keeps a value; null or empty removes it.</summary>
    void Set(Guid cardId, string key, string? value);

    /// <summary>Gives everything kept under one id to another; nothing happens when there is none.</summary>
    void Move(Guid from, Guid to);
}

/// <summary>A request that can't be sent or read, with a message for the user.</summary>
public sealed class ApiRequestException(string message) : Exception(message)
{
    /// <summary>Why there was no answer in a few words of Maswadda's own, without the name of a server; null when nobody said.</summary>
    public string? Reason { get; init; }
}
