using System.Security.Cryptography;
using Microsoft.AspNetCore.Cryptography.KeyDerivation;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Infrastructure;

public sealed class Pbkdf2PasswordHasherTests
{
    private readonly Pbkdf2PasswordHasher _hasher = new();

    // Hashes nuevos con 600 000 iteraciones (OWASP) y el costo guardado en el propio hash.
    [Fact]
    public void A_new_hash_uses_the_current_cost_and_does_not_need_rehash()
    {
        var hash = _hasher.Hash("Correct horse 1!");

        Assert.StartsWith("v2.600000.", hash);
        Assert.True(_hasher.Verify("Correct horse 1!", hash));
        Assert.False(_hasher.Verify("wrong", hash));
        Assert.False(_hasher.NeedsRehash(hash));
    }

    [Fact]
    public void An_old_hash_still_verifies_and_asks_to_be_rehashed()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = KeyDerivation.Pbkdf2("Correct horse 1!", salt, KeyDerivationPrf.HMACSHA256, 100_000, 32);
        var legacy = $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";

        Assert.True(_hasher.Verify("Correct horse 1!", legacy));
        Assert.True(_hasher.NeedsRehash(legacy));
    }
}
