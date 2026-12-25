using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Maswadda.Application.Sharing;

namespace Maswadda.Infrastructure.Sharing;

/// <summary>An address of one network adapter, as Windows describes it.</summary>
public sealed record AdapterAddress(IPAddress Address, string Name, string Description, NetworkInterfaceType Type, bool HasGateway);

/// <inheritdoc cref="IShareAddresses"/>
public sealed class NetworkShareAddresses : IShareAddresses
{
    private static readonly string[] VirtualNames = ["vEthernet", "Hyper-V", "VirtualBox", "VMware", "WSL", "Docker", "Host-Only", "Loopback", "Bluetooth", "Wi-Fi Direct"];
    private static readonly string[] VpnNames = ["VPN", "WireGuard", "TAP-", "Tailscale", "ZeroTier", "Fortinet", "AnyConnect", "GlobalProtect", "OpenVPN"];

    public IReadOnlyList<ShareAddress> All()
    {
        try
        {
            return Choose(NetworkInterface.GetAllNetworkInterfaces()
                .Where(a => a.OperationalStatus == OperationalStatus.Up)
                .SelectMany(a =>
                {
                    IPInterfaceProperties properties = a.GetIPProperties();
                    bool hasGateway = properties.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any));
                    return properties.UnicastAddresses.Select(u => new AdapterAddress(u.Address, a.Name, a.Description, a.NetworkInterfaceType, hasGateway));
                }));
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>
    /// A virtual adapter with a way out stays: with some setups it is the one the computer's own network goes through.
    /// </summary>
    public static IReadOnlyList<ShareAddress> Choose(IEnumerable<AdapterAddress> adapters) =>
        [.. adapters
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) && a.Address.GetAddressBytes() is not [169, 254, ..])
            .Where(a => a.Type != NetworkInterfaceType.Loopback && (a.HasGateway || !Has(a, VirtualNames)))
            .OrderByDescending(a => a.HasGateway)
            .ThenBy(IsVpn)
            .Select(a => new ShareAddress(a.Address, IsVpn(a) ? $"VPN, {a.Name}" : a.Name))];

    private static bool IsVpn(AdapterAddress adapter) => adapter.Type is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel || Has(adapter, VpnNames);

    private static bool Has(AdapterAddress adapter, string[] words) =>
        words.Any(w => adapter.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || adapter.Description.Contains(w, StringComparison.OrdinalIgnoreCase));
}
