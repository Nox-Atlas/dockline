using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Dockline;

static class LocalNetwork
{
    // The /24 around each private address that has a gateway, which is where a home phone sits.
    public static List<string> Neighbours()
    {
        var hosts = new List<string>();
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (card.OperationalStatus != OperationalStatus.Up) continue;
            var properties = card.GetIPProperties();
            if (!properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            foreach (var address in properties.UnicastAddresses)
            {
                if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = address.Address.GetAddressBytes();
                var isPrivate = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                if (!isPrivate) continue;
                hosts.AddRange(Enumerable.Range(1, 254).Where(i => i != b[3]).Select(i => $"{b[0]}.{b[1]}.{b[2]}.{i}"));
            }
        }
        return hosts.Distinct().ToList();
    }
}
