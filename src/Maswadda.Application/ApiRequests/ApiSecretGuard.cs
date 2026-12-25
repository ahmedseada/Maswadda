using Maswadda.Application.Variables;

namespace Maswadda.Application.ApiRequests;

/// <summary>
/// A request that would take secrets to a server the user has not chosen for them. Nothing is sent until the user answers.
/// </summary>
/// <param name="Server">Where the request would go, as <see cref="ApiSecretGuard.ServerOf"/> writes it.</param>
/// <param name="IsServerSecret">A secret variable is in the server's name, so it must not be shown.</param>
/// <param name="SavedKeys">Saved secrets that belong to another server.</param>
/// <param name="Owners">The servers they belong to, to show.</param>
/// <param name="Variables">Secret variables this card has not sent to the server yet.</param>
public sealed record ApiServerQuestion(string Server, bool IsServerSecret, IReadOnlyList<string> SavedKeys, IReadOnlyList<string> Owners, IReadOnlyList<string> Variables);

/// <summary>
/// Keeps the secrets of one card with the server they are for. The address of a card can change without the user, through
/// MCP, undo or a variable, so the check is made with the final address, just before a request goes out.
/// </summary>
public sealed class ApiSecretGuard(IApiSecretStore store, Guid cardId)
{
    private const string OwnerPrefix = "server.";
    private const string VariablesKey = "variableServers";
    private const string SecretMark = "secret ";
    private const int MaxVariableServers = 200;

    /// <summary>Scheme, host and port. The host is in its ASCII form, so a look-alike letter can be seen.</summary>
    public static string ServerOf(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string host = address.HostNameType == UriHostNameType.IPv6 ? address.Host : address.IdnHost;
        return $"{address.Scheme}://{host.ToLowerInvariant()}{(address.IsDefaultPort ? string.Empty : ":" + address.Port)}";
    }

    /// <summary>Saves a value for <paramref name="server"/>; without one it will belong to the first server the user sends it to.</summary>
    public void Keep(string key, string value, string? server)
    {
        // The owner first: a value must never be there with the owner of an older one.
        store.Set(cardId, OwnerPrefix + key, server);
        store.Set(cardId, key, value);
    }

    public void Forget(string key)
    {
        store.Set(cardId, key, null);
        store.Set(cardId, OwnerPrefix + key, null);
    }

    /// <summary>What the user must decide before these secrets may go to <paramref name="server"/>; null when all of them may.</summary>
    public ApiServerQuestion? Check(string server, bool isServerSecret, IReadOnlyCollection<string> usedKeys, IReadOnlyCollection<string> usedVariables)
    {
        ArgumentNullException.ThrowIfNull(usedKeys);
        List<(string Key, string Owner)> foreign = [.. usedKeys.Distinct().Select(k => (Key: k, Owner: OwnerOf(k))).Where(o => o.Owner is not null && Plain(o.Owner) != server).Select(o => (o.Key, o.Owner!))];
        IReadOnlySet<string> allowed = VariableServers().ToHashSet(StringComparer.Ordinal);
        List<string> variables = [.. usedVariables.Distinct(StringComparer.OrdinalIgnoreCase).Where(v => !allowed.Contains(Line(v, server)))];
        return foreign.Count == 0 && variables.Count == 0 ? null
            : new ApiServerQuestion(server, isServerSecret, [.. foreign.Select(f => f.Key)],
                [.. foreign.Select(f => f.Owner.StartsWith(SecretMark, StringComparison.Ordinal) ? "a server with a secret name" : f.Owner).Distinct()], variables);
    }

    /// <summary>The user's click: exactly the secrets of the question may go to its server from now on.</summary>
    public void Allow(ApiServerQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        foreach (string key in question.SavedKeys)
        {
            SetOwner(key, question.Server, question.IsServerSecret);
        }

        if (question.Variables.Count > 0)
        {
            store.Set(cardId, VariablesKey, string.Join('\n', VariableServers().Concat(question.Variables.Select(v => Line(v, question.Server))).Distinct().TakeLast(MaxVariableServers)));
        }
    }

    /// <summary>Gives secrets that were saved before the card had an address to the server they are now sent to.</summary>
    public void Claim(string server, bool isServerSecret, IEnumerable<string> usedKeys)
    {
        foreach (string key in usedKeys.Distinct().Where(k => OwnerOf(k) is null).ToList())
        {
            SetOwner(key, server, isServerSecret);
        }
    }

    /// <summary>The names of the secret variables in a text, by what stays as written when secrets are left out.</summary>
    public static IReadOnlyList<string> SecretNames(VariableText withoutSecrets)
    {
        ArgumentNullException.ThrowIfNull(withoutSecrets);
        return [.. VariableSyntax.Names(withoutSecrets.Text).Except(withoutSecrets.Missing, StringComparer.OrdinalIgnoreCase)];
    }

    private static string Plain(string owner) => owner.StartsWith(SecretMark, StringComparison.Ordinal) ? owner[SecretMark.Length..] : owner;

    private static string Line(string variable, string server) => $"{variable.ToLowerInvariant()} {server}";

    private void SetOwner(string key, string server, bool isServerSecret) => store.Set(cardId, OwnerPrefix + key, (isServerSecret ? SecretMark : string.Empty) + server);

    /// <summary>An owner that can't be read is still an owner, only no server matches it.</summary>
    private string? OwnerOf(string key) => store.Keys(cardId).Contains(OwnerPrefix + key) ? store.Get(cardId, OwnerPrefix + key) ?? "an unknown server" : null;

    private string[] VariableServers() => store.Get(cardId, VariablesKey)?.Split('\n') ?? [];
}
