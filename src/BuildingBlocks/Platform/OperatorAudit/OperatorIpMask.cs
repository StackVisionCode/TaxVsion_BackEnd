using System.Net;
using System.Net.Sockets;

namespace BuildingBlocks.Platform.OperatorAudit;

/// <summary>IP del operador recortada a su red: /24 en IPv4 y /48 en IPv6.</summary>
public static class OperatorIpMask
{
    public static string? Mask(IPAddress? address)
    {
        if (address is null)
            return null;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            bytes[3] = 0;
            return $"{new IPAddress(bytes)}/24";
        }

        Array.Clear(bytes, 6, bytes.Length - 6);
        return $"{new IPAddress(bytes)}/48";
    }
}
