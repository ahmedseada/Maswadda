using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>The map of the websites, the second way to look at the same apps.</summary>
public sealed partial class DeployElementViewModel
{
    private DeployMap? _map;
    private bool _cameFromMap;

    public ICommand ShowMapCommand { get; private set; } = null!;

    /// <summary>The websites with the apps in them; null while it is not shown.</summary>
    public DeployMap? Map
    {
        get => _map;
        private set => SetProperty(ref _map, value);
    }

    public bool ShowsMap => Map is not null && !IsEmpty && !ShowsIis && !ShowsLog && !ShowsUpdate;

    private void ShowMap()
    {
        if (!ShowsMap)
        {
            Apps.ChooseNone(); // the line above would be about them, and they are not to be seen
            ShowPart(null, new DeployMap(this));
        }
    }

    /// <summary>One app of the map with all that it can do.</summary>
    internal void ShowApp(DeployRow row)
    {
        ShowPart(null);
        Apps.Reveal(row);
    }

    internal void ShowInIis(string site, string path)
    {
        ShowIis();
        Iis?.Reveal(site, path);
    }

    internal async Task MoveOnMapAsync(DeployMapApp app, string site, string? pool)
    {
        try
        {
            if (Map is { } map)
            {
                await map.DropAsync(app, site, pool);
            }
        }
        catch (Exception ex)
        {
            Report("Move", ex);
        }
    }

    /// <summary>A drop can go wrong, so it asks. The menu, where the pool is chosen by its name, does not.</summary>
    internal async Task AskPutInPoolAsync(DeployRow row, string pool)
    {
        if (row.Installed is not { } there)
        {
            return;
        }

        IisPool? next = Runs?.Picture?.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, pool));
        string shared = next is { Uses.Count: > 0 } ? $", together with {(next.Uses.Count == 1 ? next.Uses[0] : $"{next.Uses.Count} others")}" : string.Empty;
        if (await ConfirmAsync($"Put {row.Name} into the pool “{pool}”?", $"It is in “{there.LivePool}” now. Then it runs as {(next is null ? "its new pool does" : $"{AccountOf(pool)}{shared}")}. It starts anew, and no files are copied.", "Put It There", DialogTone.Info))
        {
            await PutInPoolAsync([row], pool);
        }
    }
}
