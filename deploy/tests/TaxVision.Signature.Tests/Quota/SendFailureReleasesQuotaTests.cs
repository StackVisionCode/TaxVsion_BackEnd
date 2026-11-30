using System.Collections;
using System.Reflection;
using BuildingBlocks.Quotas;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Tests.Application.Offboarding;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>Un envío que no llega a salir devuelve la unidad que reservó.</summary>
public sealed class SendFailureReleasesQuotaTests
{
    [Fact]
    public async Task A_send_rejected_by_the_request_releases_the_unit()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        // Sin firmantes: el agregado rechaza el envío después de reservar.
        var request = PreparerRequests.Draft(harness.Tenant, harness.Author);

        var result = await harness.SendAsync(request);

        Assert.True(result.IsFailure);
        Assert.Equal(
            QuotaReservationStatus.Released,
            harness.Ledger.StatusOf(harness.Tenant, SignatureRequestQuota.Key, request.Id.ToString("D"))
        );
        var usage = harness.CurrentUsage();
        Assert.Equal(0, usage.Used);
        Assert.Equal(0, usage.Reserved);
    }

    [Fact]
    public async Task A_failed_scheduled_send_keeps_its_reservation_for_the_next_attempt()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        Assert.True((await harness.ScheduleAsync(request, DateTime.UtcNow.AddMinutes(5))).IsSuccess);
        ClearSigners(request);

        var result = await harness.SendAsync(request);

        Assert.True(result.IsFailure);
        Assert.Equal(
            QuotaReservationStatus.Reserved,
            harness.Ledger.StatusOf(harness.Tenant, SignatureRequestQuota.Key, request.Id.ToString("D"))
        );
    }

    // Fuerza el fallo del agregado sin cambiar su estado (sigue programada).
    private static void ClearSigners(SignatureRequest request) =>
        (
            (IList)
                typeof(SignatureRequest)
                    .GetField("_signers", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(request)!
        ).Clear();
}
