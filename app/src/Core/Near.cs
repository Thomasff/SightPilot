using System.Net;
using System.Net.Sockets;

namespace SightPilot;

/// <summary>A service on this computer or in the local network, such as Ollama. For both of our clients: Agent.csproj compiles it as well.</summary>
static class Near {
    /// <summary>Only by its number: a name may lead anywhere. As near() in app/web/src/settings/services.ts.</summary>
    public static bool Is(Uri at) => at.IsLoopback || IPAddress.TryParse(at.Host, out var ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6
        ? ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal
        : ip.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [169, 254, ..]);
}
