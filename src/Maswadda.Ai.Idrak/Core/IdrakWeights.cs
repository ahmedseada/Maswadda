using Idrak;
using Idrak.Abstraction;
using Idrak.Models;
using Idrak.Models.Abstractions;

namespace Maswadda.Ai.Idrak;

/// <summary>Idrak's own weight formats and placements, found by the names it gives them.</summary>
public static class IdrakWeights
{
    /// <summary>The formats offered for a chat model, largest first: Idrak's own ladder of them (<see cref="WeightMixes.Ladder"/>).</summary>
    public static IReadOnlyList<IElementType> Formats => [.. WeightMixes.Ladder.Reverse()];

    /// <summary>The placements that can be chosen besides <see cref="WeightPlacements.Auto"/>, which is Idrak's own choice.</summary>
    public static IReadOnlyList<string> Placements => [.. WeightPlacements.All.Select(p => p.Name).Where(n => n != WeightPlacements.Auto)];

    /// <summary>The built-in type of that name; null for null.</summary>
    public static IElementType? Named(string? name) => name is null ? null
        : BuiltInTypes.All.Types.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new NotSupportedException($"Idrak has no format named {name}.");

    /// <summary>The placement of that name; null for null.</summary>
    public static IWeightPlacement? PlacementNamed(string? name) => name is null ? null
        : WeightPlacements.All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new NotSupportedException($"Idrak has no placement named {name}.");

    /// <summary>Whether Idrak gives a model's parts different formats when <paramref name="weights"/> is asked, as its mix by roles says.</summary>
    public static bool IsMixed(IElementType weights) =>
        WeightMixes.Of(WeightMixes.Roles).TypeOf(WeightMatrix.Of("head", [1, 1]), weights) is not null;
}
