using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TaxVision.Signature.Application.Requests.Commands.LegalHold;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using Wolverine.Tracking;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// PB-11: el legal hold de una solicitud llega a CloudStorage con el fin de su plazo de conservación, para que
/// la biblioteca no deje borrar el PDF firmado ni el acta. Base temporal: nunca toca datos de la flota.
/// </summary>
public sealed class SignatureRetentionAnnouncementIntegrationTests(PurgeHostFixture host)
    : IClassFixture<PurgeHostFixture>
{
    private readonly Guid _tenantId = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task PlacingAndLiftingALegalHold_AnnouncesTheRetentionToCloudStorage()
    {
        var (requestId, completedAtUtc) = await SeedCompletedAsync();
        var userId = Guid.NewGuid();

        var placed = await AnnouncedAsync(new PlaceLegalHoldCommand(_tenantId, requestId, userId, "Litigation"));
        var lifted = await AnnouncedAsync(new LiftLegalHoldCommand(_tenantId, requestId, userId));

        Assert.True(placed.LegalHold);
        Assert.False(lifted.LegalHold);
        // Sin ajustes propios la oficina conserva 7 años desde que se completó.
        Assert.Equal(completedAtUtc.AddYears(7), placed.RetainUntilUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(placed.RetainUntilUtc, lifted.RetainUntilUtc);
    }

    private async Task<SignatureRequestRetentionChangedIntegrationEvent> AnnouncedAsync(object command)
    {
        var session = await host
            .Factory.Services.GetRequiredService<IHost>()
            .TrackActivity()
            .Timeout(TimeSpan.FromSeconds(60))
            .DoNotAssertOnExceptionsDetected()
            .InvokeMessageAndWaitAsync(command);
        return Assert.Single(
            session.Sent.MessagesOf<SignatureRequestRetentionChangedIntegrationEvent>(),
            evt => evt.TenantId == _tenantId
        );
    }

    private async Task<(Guid RequestId, DateTime CompletedAtUtc)> SeedCompletedAsync()
    {
        var limits = TestSignatureLimits.Default;
        var request = SignatureRequest
            .CreateDraft(limits, _tenantId, Guid.NewGuid(), "Return", null, "Fiscal", 72, false, false, false)
            .Value;
        var document = request.AddDocument(limits, Guid.NewGuid(), "Return").Value;
        var signer = request
            .AddSigner(limits, SignerEmail.Create("s@example.test").Value, SignerFullName.Create("Signer").Value, null)
            .Value;
        Assert.True(
            request
                .PlaceField(
                    TestSignatureLimits.MaxFieldsPerSigner,
                    signer.Id,
                    document.Id,
                    SignatureFieldKind.Signature,
                    FieldPosition.Create(1, 0.1, 0.1, 0.2, 0.05).Value,
                    null,
                    true
                )
                .IsSuccess
        );
        Assert.True(
            request
                .AttachVerifiedDocument(
                    document.Id,
                    VerifiedDocument.Create(DocumentHash.Create(new string('a', 64)).Value, 5).Value
                )
                .IsSuccess
        );
        var completedAtUtc = DateTime.UtcNow.AddYears(-1);
        Assert.True(request.Send(completedAtUtc.AddDays(-1)).IsSuccess);
        Assert.True(request.MarkSignerSigned(signer.Id, completedAtUtc, "127.0.0.1", "tests").IsSuccess);

        await using var db = host.Database.NewContext(_tenantId);
        db.SignatureRequests.Add(request);
        await db.SaveChangesAsync();
        var stored = await db
            .SignatureRequests.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(r => r.Id == request.Id);
        return (request.Id, stored.CompletedAtUtc!.Value);
    }
}
