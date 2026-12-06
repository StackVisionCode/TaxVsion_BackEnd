using System.Net;
using BuildingBlocks.Security;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Security;

/// <summary>
/// Guard SSRF de los hosts de salida que configura un operador o una oficina: nada de la red propia, loopback,
/// enlace local ni metadatos de nube, también cuando el nombre resuelve a una de esas direcciones.
/// </summary>
public sealed class OutboundHostGuardTests
{
    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST.")]
    [InlineData("api.localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.10")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.20")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("[::1]")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("224.0.0.1")]
    [InlineData("metadata.google.internal")]
    [InlineData("metadata")]
    [InlineData("rabbitmq")]
    [InlineData("sqlserver")]
    [InlineData("mail.corp.internal")]
    [InlineData("printer.local")]
    [InlineData("2130706433")]
    [InlineData("0x7f000001")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("smtp.example.com:25")]
    [InlineData("http://smtp.example.com")]
    public void Internal_or_malformed_hosts_are_rejected(string host) =>
        Assert.False(OutboundHostGuard.IsAllowedHostName(host));

    [Theory]
    [InlineData("smtp.gmail.com")]
    [InlineData("smtp.sendgrid.net")]
    [InlineData("mail.smtp2go.com.")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2001:4860:4860::8888")]
    public void Public_hosts_are_allowed(string host) => Assert.True(OutboundHostGuard.IsAllowedHostName(host));

    [Fact]
    public async Task A_public_name_that_resolves_to_an_internal_address_is_rejected()
    {
        var resolved = await OutboundHostGuard.ResolveAllowedAsync(
            "rebind.example.com",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.7") }),
            CancellationToken.None
        );

        Assert.Empty(resolved);
    }

    [Fact]
    public async Task A_public_name_with_public_addresses_returns_them()
    {
        var resolved = await OutboundHostGuard.ResolveAllowedAsync(
            "smtp.example.com",
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }),
            CancellationToken.None
        );

        Assert.Equal([IPAddress.Parse("93.184.216.34")], resolved);
    }

    [Fact]
    public async Task A_name_that_does_not_resolve_returns_nothing()
    {
        var resolved = await OutboundHostGuard.ResolveAllowedAsync(
            "missing.example.com",
            (_, _) => Task.FromException<IPAddress[]>(new System.Net.Sockets.SocketException(11001)),
            CancellationToken.None
        );

        Assert.Empty(resolved);
    }
}
