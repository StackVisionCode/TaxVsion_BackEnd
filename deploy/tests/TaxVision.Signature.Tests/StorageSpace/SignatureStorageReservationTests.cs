using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Delivery;
using TaxVision.Signature.Application.StorageSpace;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Tests.Delivery;
using TaxVision.Signature.Tests.Quota;

namespace TaxVision.Signature.Tests.StorageSpace;

/// <summary>CloudStorage simulado: contesta siempre lo mismo y recuerda lo que se le pidió.</summary>
internal sealed class FakeStorageSpace : ISignatureStorageSpaceClient
{
    public StorageSpaceAnswer? Answer { get; set; } = new(true, 0, false);
    public List<(Guid ReservationId, long Bytes)> Asked { get; } = [];

    public static SignatureStorageReservation Granting() => new(new FakeStorageSpace(), new InMemoryFiles());

    public Task<StorageSpaceAnswer?> ReserveAsync(Guid tenantId, Guid reservationId, long bytes, CancellationToken ct)
    {
        Asked.Add((reservationId, bytes));
        return Task.FromResult(Answer);
    }
}

/// <summary>Una solicitud aparta su espacio antes de pedirle la firma a nadie y lo devuelve cuando termina.</summary>
public sealed class SignatureStorageReservationTests
{
    private const long Megabyte = 1024 * 1024;
    private static readonly StorageSpaceAnswer Full = new(false, 5 * Megabyte, false);

    [Fact]
    public async Task Sending_reserves_space_for_the_request_and_confirms_it()
    {
        var office = new SignatureQuotaHarness();
        var request = office.Ready();
        office.Files.Available(office.Tenant, request.Documents[0].OriginalFileId, 3 * Megabyte);

        Assert.True((await office.SendAsync(request, office.Author)).IsSuccess);

        var asked = Assert.Single(office.Space.Asked);
        Assert.Equal(request.Id, asked.ReservationId);
        Assert.True(asked.Bytes > 3 * Megabyte);
        Assert.Equal(request.Id, Assert.Single(Confirmed(office.Bus)).ReservationId);
    }

    [Fact]
    public async Task Without_space_nobody_is_asked_to_sign_and_the_error_says_how_much_is_missing()
    {
        var office = new SignatureQuotaHarness(limit: 5);
        office.Space.Answer = Full;
        var request = office.Ready();
        var before = request.Status;

        var result = await office.SendAsync(request, office.Author);

        Assert.Equal(StorageSpaceErrors.InsufficientCode, result.Error.Code);
        Assert.Equal(5L, result.Error.Params!["missingMb"]);
        Assert.Equal(before, request.Status);
        Assert.Equal(0, office.CurrentUsage().Reserved + office.CurrentUsage().Consumed);
        Assert.Empty(office.Bus.Messages);
    }

    [Fact]
    public async Task A_suspended_office_gets_its_own_error()
    {
        var office = new SignatureQuotaHarness();
        office.Space.Answer = new(false, 0, true);

        var result = await office.SendAsync(office.Ready(), office.Author);

        Assert.Equal("StorageQuota.Suspended", result.Error.Code);
    }

    [Fact]
    public async Task An_automatic_send_is_not_stopped_by_space()
    {
        var office = new SignatureQuotaHarness();
        office.Space.Answer = Full;
        var request = office.Ready();

        Assert.True((await office.SendAsync(request)).IsSuccess);

        Assert.Single(office.Space.Asked);
        Assert.Equal(SignatureRequestStatus.InProgress, request.Status);
    }

    [Fact]
    public async Task If_cloud_storage_does_not_answer_the_request_is_sent()
    {
        var office = new SignatureQuotaHarness();
        office.Space.Answer = null;
        var request = office.Ready();

        Assert.True((await office.SendAsync(request, office.Author)).IsSuccess);

        Assert.Equal(SignatureRequestStatus.InProgress, request.Status);
    }

    [Fact]
    public async Task Scheduling_without_space_is_refused()
    {
        var office = new SignatureQuotaHarness(limit: 5);
        office.Space.Answer = Full;
        var request = office.Ready();

        var result = await office.ScheduleAsync(request, DateTime.UtcNow.AddDays(1));

        Assert.Equal(StorageSpaceErrors.InsufficientCode, result.Error.Code);
        Assert.NotEqual(SignatureRequestStatus.Scheduled, request.Status);
    }

    [Fact]
    public async Task Canceling_gives_the_space_back()
    {
        var office = new SignatureQuotaHarness();
        var sent = office.Ready();
        await office.SendAsync(sent, office.Author);
        var scheduled = office.Ready();
        await office.ScheduleAsync(scheduled, DateTime.UtcNow.AddDays(1));

        Assert.True((await office.CancelAsync(sent)).IsSuccess);
        Assert.True((await office.CancelScheduleAsync(scheduled)).IsSuccess);

        Assert.Equal([sent.Id, scheduled.Id], Released(office.Bus).Select(released => released.ReservationId));
    }

    [Fact]
    public void The_estimate_counts_sealed_files_certificate_and_drawn_signatures()
    {
        var request = new DeliveryTestKit(
            sendCertificate: true,
            certificateMode: CertificateGenerationMode.SingleForRequest
        ).Request;
        var sizes = request.Documents.ToDictionary(document => document.Id, _ => Megabyte);

        var estimate = SignatureStorageEstimate.For(request, sizes);

        Assert.Equal(
            2 * (Megabyte + SignatureStorageEstimate.SealingOverheadBytes)
                + SignatureStorageEstimate.CertificateBytes
                + 2 * SignatureStorageEstimate.SignatureImageBytes,
            estimate
        );
    }

    [Fact]
    public void With_several_customers_the_estimate_counts_their_portal_copies()
    {
        var request = new DeliveryTestKit(
            sendCertificate: true,
            firstSignerCustomerId: Guid.NewGuid(),
            secondSignerCustomerId: Guid.NewGuid()
        ).Request;
        var sizes = request.Documents.ToDictionary(document => document.Id, _ => Megabyte);

        var estimate = SignatureStorageEstimate.For(request, sizes);

        // Cada documento lo firma un cliente: el final y una copia.
        var perDocument =
            Megabyte + SignatureStorageEstimate.SealingOverheadBytes + SignatureStorageEstimate.CertificateBytes;
        Assert.Equal(4 * perDocument + 2 * SignatureStorageEstimate.SignatureImageBytes, estimate);
    }

    [Fact]
    public async Task When_everything_is_saved_the_reservation_is_released()
    {
        var kit = new DeliveryTestKit().Seal();

        await Finish(kit);

        Assert.Equal(kit.Request.Id, Assert.Single(Released(kit.Bus)).ReservationId);
        Assert.Empty(kit.Bus.Messages.OfType<CreateCustomerPortalCopiesCommand>());
    }

    [Fact]
    public async Task A_portal_copy_that_did_not_fit_is_tried_again_later_and_keeps_the_reservation()
    {
        var kit = new DeliveryTestKit(
            firstSignerCustomerId: Guid.NewGuid(),
            secondSignerCustomerId: Guid.NewGuid()
        ).Seal();
        kit.Storage.FailCopiesOf.Add(kit.Request.Documents[1].SealedFileId!.Value);

        await Finish(kit);

        Assert.Empty(Released(kit.Bus));
        Assert.Single(kit.Bus.Messages.OfType<CreateCustomerPortalCopiesCommand>());

        kit.Storage.FailCopiesOf.Clear();
        await Finish(kit);

        Assert.Single(Released(kit.Bus));
        Assert.Equal(2, kit.Request.CustomerCopies.Count);
    }

    [Fact]
    public async Task A_certificate_still_on_its_way_keeps_the_reservation()
    {
        var kit = new DeliveryTestKit(sendCertificate: true).Seal(certificatesAvailable: false);

        await Finish(kit);

        Assert.Empty(Released(kit.Bus));
    }

    private static Task Finish(DeliveryTestKit kit) =>
        CreateCustomerPortalCopiesHandler.Handle(
            new CreateCustomerPortalCopiesCommand(kit.Request.TenantId, kit.Request.Id),
            new SingleRequestRepository(kit.Request),
            new CustomerPortalCopier(kit.Storage, kit.Files, new FreeLock(), NullLogger<CustomerPortalCopier>.Instance),
            new NoOpUnitOfWork(),
            kit.Bus,
            new FixedCorrelation(),
            CancellationToken.None
        );

    private static IEnumerable<StorageReservationConfirmedIntegrationEvent> Confirmed(CapturingBus bus) =>
        bus.Messages.OfType<StorageReservationConfirmedIntegrationEvent>();

    private static IEnumerable<StorageReservationReleasedIntegrationEvent> Released(CapturingBus bus) =>
        bus.Messages.OfType<StorageReservationReleasedIntegrationEvent>();

    private sealed class FreeLock : IDistributedLock
    {
        public Task<ILockHandle> AcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default) =>
            Task.FromResult<ILockHandle>(new Handle(key));
    }

    private sealed class Handle(string key) : ILockHandle
    {
        public bool IsAcquired => true;
        public string Key => key;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
