using Microsoft.Extensions.Caching.Memory;
using TaxVision.Signature.Application.Quota.Policy;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Infrastructure.Quota;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>
/// Decisión del dueño (2026-12-01): la cuota de firmas se hace cumplir por defecto. Pro y Starter frenan al llegar a su
/// cupo; Enterprise (ilimitado) nunca frena.
/// </summary>
public sealed class SignatureQuotaEnforcedByDefaultTests
{
    private static SignatureQuotaMode DefaultMode => SignatureQuotaPolicy.CreateDefault(DateTime.UtcNow).Mode;

    [Fact]
    public void The_default_mode_is_enforce()
    {
        Assert.Equal(SignatureQuotaMode.Enforce, DefaultMode);
    }

    [Fact]
    public async Task Without_a_stored_policy_the_reader_and_the_startup_announcement_enforce()
    {
        var policies = new InMemorySignatureQuotaPolicies();
        var reader = new CachedSignatureQuotaModeReader(policies, new MemoryCache(new MemoryCacheOptions()));

        var announced = Assert.Single(
            await new SignatureQuotaModeSource(policies).CurrentAsync(CancellationToken.None)
        );

        Assert.Equal(SignatureQuotaMode.Enforce, await reader.GetAsync(CancellationToken.None));
        Assert.Equal(
            ("Enforce", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)),
            (announced.Mode, announced.ChangedAtUtc)
        );
    }

    [Theory]
    [InlineData(250)]
    [InlineData(50)]
    public async Task Pro_and_starter_stop_at_their_limit(long limit)
    {
        var harness = new SignatureQuotaHarness(DefaultMode, limit);
        for (var sent = 0; sent < limit; sent++)
            Assert.True((await harness.SendAsync(harness.Ready())).IsSuccess);

        var denied = await harness.SendAsync(harness.Ready());

        Assert.Equal("Signature.Quota.Exceeded", denied.Error.Code);
    }

    [Fact]
    public async Task Enterprise_without_a_limit_never_stops()
    {
        var harness = new SignatureQuotaHarness(DefaultMode, limit: null);

        for (var sent = 0; sent < 300; sent++)
            Assert.True((await harness.SendAsync(harness.Ready())).IsSuccess);
    }
}
