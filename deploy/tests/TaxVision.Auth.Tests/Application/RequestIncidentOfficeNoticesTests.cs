using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Auth.Application.Platform.Incidents;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Platform.Events;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F3-L07: «avisar a las oficinas» marca cada oficina pendiente y deja un evento por oficina, cada uno solo con los
/// datos de esa oficina y sin nombres ni texto libre. Un reintento del traductor repite el mismo id de evento.
/// </summary>
public sealed class RequestIncidentOfficeNoticesTests
{
    private const string Reason = "Offices must warn their affected clients.";

    [Fact]
    public async Task Publishes_one_event_per_pending_office_without_names()
    {
        var skipped = Guid.NewGuid();
        var incident = SecurityIncidentTests.Notifying(
            SecurityIncidentTests.Office(SecurityIncidentTests.OfficeA, ("CA", 400), ("NV", 20)),
            SecurityIncidentTests.Office(SecurityIncidentTests.OfficeB, ("TX", 180)),
            SecurityIncidentTests.Office(skipped, ("NY", 3)) with
            {
                NoNoticeReason = "Office already informed in person.",
            }
        );
        var incidents = new InMemorySecurityIncidentRepository();
        incidents.Incidents.Add(incident);
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);

        var result = await RequestIncidentOfficeNoticesHandler.Handle(
            new RequestIncidentOfficeNoticesCommand(
                incident.Id,
                AuthOperatorStamps.OperatorId,
                Reason,
                AuthOperatorStamps.Operator
            ),
            incidents,
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var raised = incident.DomainEvents.OfType<SecurityIncidentOfficeNoticeRequested>().ToList();
        var published = raised
            .Select(evt => SecurityIncidentOfficeNoticeRequestedDomainEventHandler.Handle(evt, new AvatarCorrelation()))
            .ToList();

        Assert.Equal(
            [SecurityIncidentTests.OfficeA, SecurityIncidentTests.OfficeB],
            published.Select(evt => evt.TenantId).Order()
        );
        var officeA = published.Single(evt => evt.TenantId == SecurityIncidentTests.OfficeA);
        Assert.Equal(420, officeA.AffectedCount);
        Assert.Equal(incident.Id, officeA.IncidentId);
        Assert.Equal(nameof(SecurityIncidentSeverity.High), officeA.Severity);
        Assert.Equal(nameof(SecurityIncidentDataEncryption.NotEncrypted), officeA.DataEncryption);
        Assert.Equal(180, published.Single(evt => evt.TenantId == SecurityIncidentTests.OfficeB).AffectedCount);

        // Sin nombres ni texto libre: los únicos textos son códigos y la correlación.
        var texts = typeof(SecurityIncidentOfficeNoticeRequestedIntegrationEvent)
            .GetProperties()
            .Where(property => property.PropertyType == typeof(string))
            .Select(property => property.Name)
            .Order();
        Assert.Equal(["CorrelationId", "DataEncryption", "Severity"], texts);

        // Mismo evento de dominio, mismo id: Notification no manda un segundo correo.
        var again = SecurityIncidentOfficeNoticeRequestedDomainEventHandler.Handle(raised[0], new AvatarCorrelation());
        Assert.Equal(published[0].EventId, again.EventId);
        Assert.NotEqual(published[0].EventId, published[1].EventId);

        Assert.All(
            incident.Offices.Where(o => o.OfficeTenantId != skipped),
            o => Assert.NotNull(o.NoticeRequestedAtUtc)
        );
        Assert.Null(incident.Offices.Single(o => o.OfficeTenantId == skipped).NoticeRequestedAtUtc);

        // Guarda antes de publicar la auditoría.
        Assert.Equal([0], unitOfWork.PublishedAtSave);
        var audit = AuthOperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SecurityIncidentAudit.OfficeNoticesRequested, audit.Action);
        Assert.Equal(Reason, audit.Reason);
        Assert.DoesNotContain("Exposed backup bucket", audit.AfterJson ?? string.Empty);
    }

    [Fact]
    public async Task Nothing_pending_publishes_nothing()
    {
        var incident = SecurityIncidentTests.Notifying(
            SecurityIncidentTests.Office(SecurityIncidentTests.OfficeA, ("CA", 4))
        );
        Assert.True(incident.RequestOfficeNotices(SecurityIncidentTests.Now).IsSuccess);
        incident.ClearDomainEvents();
        var incidents = new InMemorySecurityIncidentRepository();
        incidents.Incidents.Add(incident);
        var bus = new FakeMessageBus();

        var result = await RequestIncidentOfficeNoticesHandler.Handle(
            new RequestIncidentOfficeNoticesCommand(
                incident.Id,
                AuthOperatorStamps.OperatorId,
                Reason,
                AuthOperatorStamps.Operator
            ),
            incidents,
            new OrderedUnitOfWork(bus),
            bus,
            CancellationToken.None
        );

        Assert.Equal(SecurityIncidentErrors.NoOfficesPending, result.Error);
        Assert.Empty(incident.DomainEvents);
        Assert.Empty(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }
}
