namespace Maswadda.Application.Arena;

/// <summary>
/// The order models run in: each wave's models are loaded together and run side by side; waves run one after another,
/// with the previous wave's models released first.
/// </summary>
public sealed record ArenaSchedule(IReadOnlyList<IReadOnlyList<string>> Waves, bool IsParallel, string Summary);
