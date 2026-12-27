using Maswadda.Application.ApiRequests;

namespace Maswadda.Application.RequestChains;

/// <summary>
/// The saved secrets of one step that is written in a chain. They are in the store under the chain's card, each step apart, so all of
/// them go away with the card. A new step has an ID of its own, so it never finds those of an older one, and an undo does.
/// </summary>
/// <param name="chain">The chain's card, for a form that has an ID of its own; else the card a caller names.</param>
public sealed class StepSecrets(IApiSecretStore store, string stepId, Guid? chain = null) : IApiSecretStore
{
    private readonly string _prefix = $"step.{stepId}.";

    public IReadOnlyCollection<string> Keys(Guid cardId) => [.. store.Keys(chain ?? cardId).Where(k => k.StartsWith(_prefix, StringComparison.Ordinal)).Select(k => k[_prefix.Length..])];

    public string? Get(Guid cardId, string key) => store.Get(chain ?? cardId, _prefix + key);

    public void Set(Guid cardId, string key, string? value) => store.Set(chain ?? cardId, _prefix + key, value);

    /// <summary>Nothing to do: the secrets stay with their step.</summary>
    public void Move(Guid from, Guid to)
    {
    }

    /// <summary>Gives a copied step the secrets of the first one, with the servers they are for.</summary>
    public static void Copy(IApiSecretStore store, Guid cardId, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(store);
        var (source, target) = (new StepSecrets(store, from), new StepSecrets(store, to));
        // The servers first: a value must never be there without its owner.
        foreach (string key in source.Keys(cardId).OrderByDescending(k => k.StartsWith("server.", StringComparison.Ordinal)))
        {
            target.Set(cardId, key, source.Get(cardId, key));
        }
    }
}
