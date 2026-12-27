using Maswadda.Application.RequestChains;

namespace Maswadda.Application.Elements;

/// <summary>Core of the Request Chain card. Saved secrets, kept values and answers are not part of it.</summary>
public sealed class RequestChainElementCore : ElementCoreBase<ChainData>
{
    public RequestChainElementCore(ChainData? data = null)
        : base(ChainRules.Normalize(data ?? new ChainData()))
    {
    }

    public static RequestChainElementCore Load(string? stored) => new(LoadData(stored, () => new ChainData()));

    public void Set(ChainData data) => Data = ChainRules.Normalize(data);

    /// <summary>The steps by name alone: what a step sends can be private.</summary>
    public override string ToPlainText() => string.Join('\n', Data.Steps.Select((s, i) => $"{i + 1}. {NameOf(s)}"));

    /// <summary>The name of a step, or its address without anything that follows a "?".</summary>
    public static string NameOf(ChainStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Name.Length > 0 ? step.Name : step.Request is { Address.Length: > 0 } request ? $"{request.Method} {request.Address}" : "Request";
    }
}
