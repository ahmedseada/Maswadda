using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>
/// The folder that IIS runs an app from, as a value of Live's sheet. All that the card says about this folder is here, so that choosing
/// another one has one place to go to.
/// </summary>
internal static class DeployIisFolder
{
    /// <summary>As IIS says it; null when it was not asked or has nothing there.</summary>
    public static string? Of(IisPicture? picture, DeployTarget target) =>
        picture?.Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, target.Site))?.Applications.FirstOrDefault(a => IisPlaces.Same(a.Path, target.Path))?.Folder is { Length: > 0 } folder ? folder : null;

    /// <param name="open">Opens it; the helper lets the user read it first.</param>
    /// <param name="choices">The folders that can be chosen; null while there is only one.</param>
    public static DeployFact FactOf(IisPicture? picture, DeployTarget target, ICommand open, string openTip, Func<IReadOnlyList<ActionDescriptor>>? choices = null) =>
        new("Folder", Of(picture, target) ?? "Its files in IIS", "The folder that IIS runs it from", null, choices, [new("fact.iisFolder", "Open", open) { ToolTip = openTip }]);
}
