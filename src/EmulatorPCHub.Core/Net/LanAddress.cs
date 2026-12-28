using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace EmulatorPCHub.Core.Net;

/// <summary>Eine IPv4-Adresse dieses PCs mit den Angaben, die für die Auswahl zählen.</summary>
public sealed record LanCandidate(string Address, bool Physical, bool HasGateway, string Description);

/// <summary>Findet die Adresse, unter der andere Geräte im Heimnetz diesen PC erreichen (z. B. das Handy).</summary>
public static class LanAddress
{
    private static readonly string[] VirtualHints =
        ["virtual", "hyper-v", "vmware", "virtualbox", "wsl", "tailscale", "zerotier", "vpn", "tap-"];

    /// <summary>Beste Adresse oder null, wenn der PC in keinem Netzwerk ist.</summary>
    public static string? Find()
    {
        try
        {
            return Pick(NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .SelectMany(n =>
                {
                    var ip = n.GetIPProperties();
                    var gateway = ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                                               !g.Address.Equals(System.Net.IPAddress.Any));
                    var physical = n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211;
                    return ip.UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                        .Select(a => new LanCandidate(a.Address.ToString(), physical, gateway, $"{n.Name} {n.Description}"));
                }));
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Nur Adressen mit Gateway (also in einem echten Netz); echte Netzwerkkarten vor virtuellen Adaptern.
    /// </summary>
    public static string? Pick(IEnumerable<LanCandidate> candidates) =>
        candidates
            .Where(c => c.HasGateway && !c.Address.StartsWith("169.254.", StringComparison.Ordinal) &&
                        !c.Address.StartsWith("127.", StringComparison.Ordinal))
            .OrderBy(c => VirtualHints.Any(h => c.Description.Contains(h, StringComparison.OrdinalIgnoreCase)) ? 1 : 0)
            .ThenBy(c => c.Physical ? 0 : 1)
            .Select(c => c.Address)
            .FirstOrDefault();
}
