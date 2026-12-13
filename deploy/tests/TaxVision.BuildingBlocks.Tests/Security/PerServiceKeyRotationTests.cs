using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Security;

/// <summary>
/// F3-01 (D-69): cada servicio cifra sus datos con su propia clave y los mensajes entre servicios usan una clave de
/// transporte aparte. La clave compartida de antes queda como "anterior" para leer y re-cifrar. Sin la configuración
/// nueva, todo se comporta como antes.
/// </summary>
public sealed class PerServiceKeyRotationTests
{
    private static readonly string Shared = Key();

    [Fact]
    public void The_secret_protector_reads_values_of_the_previous_key_and_writes_with_the_current_one()
    {
        var stored = Secret(new() { ["Encryption:MasterKey"] = Shared }).Protect("smtp-password");
        var rotated = Secret(Rotated(Key()));

        Assert.True(rotated.TryUnprotect(stored, out var plain, out _));
        Assert.Equal("smtp-password", plain);
        Assert.False(
            Secret(new() { ["Encryption:MasterKey"] = Shared }).TryUnprotect(rotated.Protect("new"), out _, out _)
        );
    }

    [Fact]
    public void Without_a_previous_key_a_value_of_another_key_still_fails()
    {
        var stored = Secret(new() { ["Encryption:MasterKey"] = Shared }).Protect("x");

        Assert.False(Secret(new() { ["Encryption:MasterKey"] = Key() }).TryUnprotect(stored, out _, out var failure));
        Assert.Equal(SecretUnprotectFailure.AuthenticationFailed, failure);
    }

    [Fact]
    public void Re_protect_moves_only_values_of_the_previous_key()
    {
        var newKey = Key();
        var oldValue = Secret(new() { ["Encryption:MasterKey"] = Shared }).Protect("token");
        var reProtector = (ISecretReProtector)Secret(Rotated(newKey));
        var currentOnly = Secret(new() { ["Encryption:MasterKey"] = newKey });

        Assert.True(reProtector.TryReProtect(oldValue, out var moved));
        Assert.True(currentOnly.TryUnprotect(moved, out var plain, out _));
        Assert.Equal("token", plain);
        Assert.False(reProtector.TryReProtect(moved, out _));
        Assert.False(reProtector.TryReProtect("not-a-cipher", out _));
    }

    [Fact]
    public void Messages_use_the_transport_key_while_each_service_keeps_its_own_data_key()
    {
        var transport = Key();
        var producer = Provider(Transport(Rotated(Key()), transport));
        var consumer = Provider(Transport(Rotated(Key()), transport));
        var binding = Binding();

        var payload = producer
            .GetRequiredService<IProtectedPayloadCodec>()
            .Protect("schema.v1", binding, new Content("secret", 1));

        Assert.Equal(
            new Content("secret", 1),
            consumer.GetRequiredService<IProtectedPayloadCodec>().Unprotect<Content>(payload, "schema.v1", binding)
        );
        var data = producer.GetRequiredService<IRotatingSecretProtector>().Protect("data");
        Assert.ThrowsAny<Exception>(() => consumer.GetRequiredService<IRotatingSecretProtector>().Unprotect(data));
    }

    [Fact]
    public void A_message_sealed_with_the_old_shared_key_is_still_opened_during_the_switch()
    {
        var before = Provider(new() { ["Encryption:MasterKey"] = Shared });
        var after = Provider(Transport(Rotated(Key()), Key()));
        var binding = Binding();

        var payload = before
            .GetRequiredService<IProtectedPayloadCodec>()
            .Protect("schema.v1", binding, new Content("in flight", 2));

        Assert.Equal(
            new Content("in flight", 2),
            after.GetRequiredService<IProtectedPayloadCodec>().Unprotect<Content>(payload, "schema.v1", binding)
        );
    }

    [Fact]
    public void Without_a_transport_key_messages_use_the_service_key_as_before()
    {
        var provider = Provider(new() { ["Encryption:MasterKey"] = Shared });
        var binding = Binding();

        var payload = provider
            .GetRequiredService<IProtectedPayloadCodec>()
            .Protect("schema.v1", binding, new Content("same", 3));

        Assert.Equal(
            new Content("same", 3),
            Provider(new() { ["Encryption:MasterKey"] = Shared })
                .GetRequiredService<IProtectedPayloadCodec>()
                .Unprotect<Content>(payload, "schema.v1", binding)
        );
    }

    private static Dictionary<string, string?> Rotated(string newKey) =>
        new()
        {
            ["Encryption:MasterKey"] = newKey,
            ["Encryption:MasterKeyVersion"] = "2",
            ["Encryption:PreviousMasterKey"] = Shared,
            ["Encryption:PreviousMasterKeyVersion"] = "1",
        };

    private static Dictionary<string, string?> Transport(Dictionary<string, string?> data, string transportKey)
    {
        data["Encryption:Transport:MasterKey"] = transportKey;
        data["Encryption:Transport:MasterKeyVersion"] = "2";
        data["Encryption:Transport:PreviousMasterKey"] = Shared;
        data["Encryption:Transport:PreviousMasterKeyVersion"] = "1";
        return data;
    }

    private static AesGcmSecretProtector Secret(Dictionary<string, string?> values) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    private static ServiceProvider Provider(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new ServiceCollection().AddProtectedPayloadProtection(configuration).BuildServiceProvider();
    }

    private static ProtectedPayloadBinding Binding() =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new ClientFormParticipant { Kind = "Customer", CustomerId = Guid.NewGuid() }
        );

    private static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private sealed record Content(string Value, int Year);
}
