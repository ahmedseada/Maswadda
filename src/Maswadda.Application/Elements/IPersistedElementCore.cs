namespace Maswadda.Application.Elements;

/// <summary>
/// An element core that owns stored data: <see cref="Save"/> returns the text written to <c>CanvasItem.TextContent</c>.
/// Lets the element framework persist any core without knowing its concrete type
/// (<see cref="ElementCoreBase{TData}"/> implements it for every core).
/// </summary>
public interface IPersistedElementCore : IElementCore
{
    /// <summary>The stored form of the core's current data (JSON for cores built on <see cref="ElementCoreBase{TData}"/>).</summary>
    string Save();
}
