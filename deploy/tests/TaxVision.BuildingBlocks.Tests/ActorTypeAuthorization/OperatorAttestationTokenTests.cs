using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>El token «solo aviso» del operador solo lee el texto vigente, firma y cierra sesión (DV2-22).</summary>
public sealed class OperatorAttestationTokenTests
{
    [Theory]
    [InlineData("GET", "/auth/platform/attestations/current")]
    [InlineData("POST", "/auth/platform/attestations/current/sign")]
    [InlineData("POST", "/auth/platform/attestations/current/sign/")]
    [InlineData("post", "/AUTH/logout")]
    public void Only_notice_routes_are_allowed(string method, string path)
    {
        Assert.True(OperatorAttestationToken.IsAllowed(method, path));
    }

    [Theory]
    [InlineData("POST", "/auth/platform/attestations/current")]
    [InlineData("GET", "/auth/platform/attestations")]
    [InlineData("POST", "/auth/platform/attestations/notices")]
    [InlineData("GET", "/auth/me")]
    [InlineData("POST", "/auth/password/change")]
    [InlineData("GET", "/customers")]
    public void Any_other_route_is_denied(string method, string path)
    {
        Assert.False(OperatorAttestationToken.IsAllowed(method, path));
    }

    [Fact]
    public void Has_its_own_audience_mark_and_error()
    {
        Assert.Equal("TaxVision.OperatorAttestation", OperatorAttestationToken.Audience);
        Assert.Equal("Attestation.Required", OperatorAttestationToken.ErrorCode);
        Assert.True(
            OperatorAttestationToken.IsRequired(
                new ClaimsPrincipal(
                    new ClaimsIdentity([
                        new Claim(OperatorAttestationToken.ClaimType, OperatorAttestationToken.Required),
                    ])
                )
            )
        );
        Assert.False(OperatorAttestationToken.IsRequired(new ClaimsPrincipal(new ClaimsIdentity())));
    }
}
