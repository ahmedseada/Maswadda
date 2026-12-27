using Maswadda.Application.Variables;

namespace Maswadda.Tests.RequestChains;

/// <summary>Variables of a pad, from memory.</summary>
public sealed class ChainVariables : IVariableResolver
{
    public event Action? Changed { add { } remove { } }

    public Dictionary<string, string> Values { get; } = [];

    public Dictionary<string, string> Secrets { get; } = [];

    public Task<VariableText> ResolveAsync(string? text, Guid boardId, bool withSecrets, CancellationToken ct = default)
    {
        bool hasSecret = false;
        List<string> missing = [];
        string filled = VariableSyntax.Replace(text, name =>
        {
            if (Secrets.TryGetValue(name, out string? secret))
            {
                hasSecret |= withSecrets;
                return withSecrets ? secret : null;
            }

            if (!Values.TryGetValue(name, out string? value))
            {
                missing.Add(name);
            }

            return value;
        });
        return Task.FromResult(new VariableText(filled, missing, hasSecret));
    }
}
