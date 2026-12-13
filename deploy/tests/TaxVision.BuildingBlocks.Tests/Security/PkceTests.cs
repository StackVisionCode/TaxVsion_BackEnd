using BuildingBlocks.Security;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Security;

public sealed class PkceTests
{
    // Vector del apéndice B del RFC 7636.
    [Fact]
    public void Challenge_matches_the_rfc_example()
    {
        Assert.Equal(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            Pkce.ChallengeFor("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk")
        );
    }

    [Fact]
    public void Verifier_is_random_and_url_safe()
    {
        var verifier = Pkce.CreateVerifier();

        Assert.Equal(43, verifier.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", verifier);
        Assert.NotEqual(verifier, Pkce.CreateVerifier());
    }
}
