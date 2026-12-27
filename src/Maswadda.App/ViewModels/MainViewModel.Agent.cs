using Maswadda.App.Elements;
using Maswadda.Application.PadAgent;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>What the agent of a Chat card may do beyond its pad: the same steps as the sidebar, the tabs and the menus.</summary>
public sealed partial class MainViewModel : IAgentShell
{
    IReadOnlyList<AgentPadName> IAgentShell.Pads => [.. Boards.Select(b => new AgentPadName(b.Id, b.Title))];

    async Task<Guid> IAgentShell.CreatePadAsync(string name)
    {
        Board? created = null;
        await EditAsync(async () => created = await _workspace.CreatePadAsync(name));
        return created!.Id;
    }

    Task IAgentShell.RenamePadAsync(Guid pad, string name) =>
        FindPad(pad) is { } found ? RenamePadAsync(found, name) : throw new InvalidOperationException("The pad was deleted.");

    Task IAgentShell.ShowAsync(Guid pad, Guid? card) => card is { } id ? OpenCardSafeAsync(pad, id) : ShowPadSafeAsync(pad);

    Task<string?> IAgentShell.SavePictureAsync() =>
        SavePicture?.Invoke() ?? throw new InvalidOperationException("The window is not open.");
}
