using System.Security.Cryptography;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Infrastructure;

public sealed class RedisValueSignerTests
{
    private const string Key = "auth:session-takeover-ticket:abc";
    private readonly RedisValueSigner _signer = new(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void A_signed_value_comes_back()
    {
        var stored = _signer.Sign(Key, """{"userId":"1"}""");

        Assert.Equal("""{"userId":"1"}""", _signer.Verify(Key, stored));
    }

    // Quien escribe en Redis sin la clave no fabrica un vale.
    [Fact]
    public void A_value_written_without_the_key_is_rejected()
    {
        Assert.Null(_signer.Verify(Key, """{"userId":"1"}"""));
        Assert.Null(_signer.Verify(Key, """AAAA.{"userId":"1"}"""));
    }

    [Fact]
    public void A_changed_value_is_rejected()
    {
        var stored = _signer.Sign(Key, """{"userId":"1"}""");

        Assert.Null(_signer.Verify(Key, stored.Replace("\"1\"", "\"2\"")));
    }

    [Fact]
    public void A_value_moved_to_another_key_is_rejected()
    {
        var stored = _signer.Sign(Key, """{"userId":"1"}""");

        Assert.Null(_signer.Verify("auth:handoff-ticket:abc", stored));
    }

    [Fact]
    public void Another_signing_key_does_not_validate_it()
    {
        var stored = _signer.Sign(Key, "x");

        Assert.Null(new RedisValueSigner(RandomNumberGenerator.GetBytes(32)).Verify(Key, stored));
    }
}
