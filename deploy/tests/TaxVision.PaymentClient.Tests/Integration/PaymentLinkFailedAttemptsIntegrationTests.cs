using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Domain.Payables;
using TaxVision.PaymentClient.Domain.PaymentLinks;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentClient.Tests.Integration;

/// <summary>
/// Contra el SQL Server real: el tope de intentos por factura cuenta los fallos de las últimas 24 h por la fecha
/// del fallo, no por la fecha en que nació el enlace.
/// </summary>
public sealed class PaymentLinkFailedAttemptsIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly string _invoiceId = $"inv-{Guid.NewGuid():N}";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = PaymentClientTestDatabase.NewContext(_tenantId);
        await db.PaymentLinks.IgnoreQueryFilters().Where(l => l.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Failures_on_an_older_link_still_count_inside_the_window()
    {
        var now = DateTime.UtcNow;
        await AddLinkAsync(createdAtUtc: now.AddHours(-25), failuresAtUtc: now.AddHours(-1));

        await using var db = PaymentClientTestDatabase.NewContext(_tenantId);
        var failed = await new PaymentLinkRepository(db).CountFailedAttemptsForExternalReferenceAsync(
            _tenantId,
            _invoiceId,
            now - PaymentLinkAttemptPolicy.FailedAttemptsWindow
        );

        Assert.Equal(PaymentLinkAttemptPolicy.MaxRedemptionAttemptsPerLink, failed);
    }

    [Fact]
    public async Task Failures_older_than_the_window_do_not_count()
    {
        var now = DateTime.UtcNow;
        await AddLinkAsync(createdAtUtc: now.AddHours(-30), failuresAtUtc: now.AddHours(-26));

        await using var db = PaymentClientTestDatabase.NewContext(_tenantId);
        var failed = await new PaymentLinkRepository(db).CountFailedAttemptsForExternalReferenceAsync(
            _tenantId,
            _invoiceId,
            now - PaymentLinkAttemptPolicy.FailedAttemptsWindow
        );

        Assert.Equal(0, failed);
    }

    private async Task AddLinkAsync(DateTime createdAtUtc, DateTime failuresAtUtc)
    {
        var link = PaymentLink
            .Create(
                _tenantId,
                null,
                Money.Create(15000, "USD").Value,
                PaymentPurpose.Create(PaymentPurposeKind.InvoicePayment, _invoiceId).Value,
                PaymentLinkToken.Generate(),
                TimeSpan.FromDays(7),
                Guid.NewGuid(),
                createdAtUtc
            )
            .Value;
        for (var i = 0; i < PaymentLinkAttemptPolicy.MaxRedemptionAttemptsPerLink; i++)
            link.MarkBlockedAfterExcessiveFailures(failuresAtUtc);

        await using var db = PaymentClientTestDatabase.NewContext(_tenantId);
        db.PaymentLinks.Add(link);
        await db.SaveChangesAsync();
    }
}
