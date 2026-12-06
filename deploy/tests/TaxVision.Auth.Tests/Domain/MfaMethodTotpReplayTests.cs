using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Domain;

public sealed class MfaMethodTotpReplayTests
{
    private static MfaMethod Totp() =>
        MfaMethod.Create(Guid.NewGuid(), Guid.NewGuid(), MfaMethodType.Totp, "cipher", null).Value;

    // Un código ya aceptado no vuelve a servir dentro de su ventana de 90 s.
    [Fact]
    public void The_same_step_is_accepted_only_once()
    {
        var method = Totp();

        Assert.True(method.TryUseTotpStep(100, DateTime.UtcNow));
        Assert.False(method.TryUseTotpStep(100, DateTime.UtcNow));
        Assert.False(method.TryUseTotpStep(99, DateTime.UtcNow));
        Assert.True(method.TryUseTotpStep(101, DateTime.UtcNow));
    }

    // Vector de la RFC 6238 (SHA-1, T = 59 s): el código "287082" es del paso 1.
    [Fact]
    public void The_service_returns_the_step_of_the_matching_code()
    {
        var service = new TotpService();
        var at = DateTime.UnixEpoch.AddSeconds(59);

        Assert.Equal(1, service.MatchStep("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", "287082", at));
        Assert.Null(service.MatchStep("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", "000000", at));
    }
}
