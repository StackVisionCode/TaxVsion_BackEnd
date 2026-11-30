using BuildingBlocks.Quotas;
using BuildingBlocks.TimeZones;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Persistence.Repositories;
using TaxVision.Signature.Tests.Delivery;
using TaxVision.Signature.Tests.Quota;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// Libro de cuota de Signature contra SQL Server (migración aplicada en una base temporal): dos envíos por la última
/// unidad nunca pasan los dos; repetir el envío no consume dos veces; si la transacción del envío se deshace, no
/// queda reserva.
/// </summary>
public sealed class SignatureQuotaConcurrencyTests : IAsyncLifetime
{
    private readonly SignatureTemporaryDatabase _database = new();
    private readonly SignatureQuotaHarness _requests = new();

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        await using var db = _database.NewContext(_requests.Tenant);
        var limits = TenantSignatureLimits.Create(_requests.Tenant);
        limits.ApplyIfNewer(
            "pro",
            1,
            TenantSignatureLimits.FallbackMaxDocumentsPerRequest,
            TenantSignatureLimits.FallbackMaxSignersPerRequest,
            TenantSignatureLimits.FallbackMaxPdfBytes,
            TenantSignatureLimits.FallbackMaxPagesPerDocument,
            TenantSignatureLimits.FallbackMaxTokenHours,
            TenantSignatureLimits.FallbackMinRetentionYears,
            TenantSignatureLimits.FallbackPurgeAllowed,
            TenantSignatureLimits.FallbackChannels,
            1,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            DateTime.UtcNow
        );
        db.TenantSignatureLimits.Add(limits);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => _database.DropAsync();

    [Fact]
    public async Task Two_sends_for_the_last_unit_never_both_pass()
    {
        var outcomes = await Task.WhenAll(HoldAndCommitAsync(), HoldAndCommitAsync());

        Assert.Single(outcomes, outcome => outcome.IsSuccess);
        Assert.Single(
            outcomes,
            outcome => outcome.IsFailure && outcome.Error.Code == SignatureQuotaErrors.ExceededCode
        );
        Assert.Equal(1, (await UsageAsync()).Used);
    }

    [Fact]
    public async Task Repeating_the_send_of_one_request_consumes_once()
    {
        var request = _requests.Ready();

        await HoldAndCommitAsync(request);
        var again = await HoldAndCommitAsync(request);

        Assert.True(again.IsSuccess);
        var usage = await UsageAsync();
        Assert.Equal(1, usage.Used);
        Assert.Equal(0, usage.Reserved);
    }

    [Fact]
    public async Task A_rolled_back_send_leaves_no_reservation()
    {
        await using (var db = _database.NewContext(_requests.Tenant))
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var quota = QuotaOn(db);
            var hold = await quota.HoldForSendAsync(_requests.Ready(), manual: true, CancellationToken.None);
            Assert.True(hold.IsSuccess);
            await quota.CommitSendAsync(hold.Value, CancellationToken.None);
            await transaction.RollbackAsync();
        }

        var usage = await UsageAsync();
        Assert.Equal(0, usage.Used);
        Assert.Equal(0, usage.Reserved);
    }

    // Un envío en su propio contexto y transacción, como el handler bajo el middleware de Wolverine.
    private async Task<BuildingBlocks.Results.Result> HoldAndCommitAsync(
        TaxVision.Signature.Domain.Requests.SignatureRequest? request = null
    )
    {
        await Task.Yield();
        await using var db = _database.NewContext(_requests.Tenant);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var quota = QuotaOn(db);
        var hold = await quota.HoldForSendAsync(request ?? _requests.Ready(), manual: true, CancellationToken.None);
        if (hold.IsFailure)
            return hold;
        await quota.CommitSendAsync(hold.Value, CancellationToken.None);
        await transaction.CommitAsync();
        return BuildingBlocks.Results.Result.Success();
    }

    private async Task<QuotaUsage> UsageAsync()
    {
        await using var db = _database.NewContext(_requests.Tenant);
        return await new QuotaLedger(db).GetUsageAsync(
            _requests.Tenant,
            SignatureRequestQuota.Key,
            UsagePeriod
                .MonthOf(DateTime.UtcNow, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), ResolvedTimeZone.Utc)
                .Key
        );
    }

    private static SignatureRequestQuota QuotaOn(SignatureDbContext db) =>
        new(
            new QuotaLedger(db),
            new TenantSignatureLimitsRepository(db),
            new UtcOffice(),
            new SignatureUsagePublisher(TimeProvider.System),
            new FixedCorrelation(),
            Microsoft.Extensions.Options.Options.Create(new SignatureQuotaOptions()),
            new FixedSignatureQuotaMode(SignatureQuotaMode.Enforce),
            TimeProvider.System,
            new ListLogger<SignatureRequestQuota>()
        );

    private sealed class UtcOffice : IOfficeTimeZone
    {
        public Task<ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(ResolvedTimeZone.Utc);
    }
}
