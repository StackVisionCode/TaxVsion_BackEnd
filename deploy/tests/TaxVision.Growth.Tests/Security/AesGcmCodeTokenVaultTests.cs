using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.Options;
using TaxVision.Growth.Infrastructure.Security;

namespace TaxVision.Growth.Tests.Security;

/// <summary>El código de una promoción se guarda cifrado y solo se lee con la clave de Growth.</summary>
public sealed class AesGcmCodeTokenVaultTests
{
    private const string Pepper = "growth-codes-pepper-for-tests-0123456789";

    private static AesGcmCodeTokenVault Vault(string? key = null, string pepper = Pepper) =>
        new(
            Options.Create(new CodeTokenEncryptionOptions { Key = key }),
            Options.Create(new CodeTokenHashingOptions { Pepper = pepper })
        );

    [Fact]
    public void A_protected_code_reveals_the_normalized_code()
    {
        var vault = Vault(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

        var protectedToken = vault.Protect("  gift-7k3q9m2x ");
        var revealed = vault.Reveal(protectedToken);

        Assert.True(revealed.IsSuccess);
        Assert.Equal("GIFT-7K3Q9M2X", revealed.Value);
        Assert.DoesNotContain("GIFT", protectedToken, StringComparison.OrdinalIgnoreCase);
        Assert.True(protectedToken.Length <= 512);
    }

    [Fact]
    public void Without_a_configured_key_it_derives_one_from_the_pepper()
    {
        var protectedToken = Vault().Protect("GIFT-7K3Q9M2X");
        var expectedKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            Encoding.UTF8.GetBytes(Pepper),
            32,
            salt: [],
            info: Encoding.UTF8.GetBytes("taxoffix.growth.codes.token-encryption.v1")
        );

        Assert.True(new AesGcmSecretProtector(expectedKey).TryUnprotect(protectedToken, out var plaintext, out _));
        Assert.Equal("GIFT-7K3Q9M2X", plaintext);
        Assert.Equal("GIFT-7K3Q9M2X", Vault().Reveal(protectedToken).Value);
        Assert.True(Vault(pepper: Pepper + "-other").Reveal(protectedToken).IsFailure);
    }

    [Fact]
    public void A_tampered_or_malformed_value_fails_without_throwing()
    {
        var vault = Vault();
        var bytes = Convert.FromBase64String(vault.Protect("GIFT-7K3Q9M2X"));
        bytes[^1] ^= 0x01;

        var tampered = vault.Reveal(Convert.ToBase64String(bytes));
        var malformed = vault.Reveal("not base64 !!");
        var empty = vault.Reveal("");

        Assert.Equal("Codes.TokenVault.Unreadable", tampered.Error.Code);
        Assert.Equal("Codes.TokenVault.Unreadable", malformed.Error.Code);
        Assert.Equal("Codes.TokenVault.NotStored", empty.Error.Code);
    }

    [Fact]
    public void A_configured_key_of_the_wrong_size_is_rejected_at_startup()
    {
        Assert.Throws<InvalidOperationException>(() => Vault(Convert.ToBase64String(new byte[16])));
    }
}
