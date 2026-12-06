using TaxVision.Auth.Application.Platform.Incidents;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F3-L07: la exportación es un CSV de conteos por oficina y estado, sin título, resumen ni nombres, y queda
/// registrada como lectura sensible.
/// </summary>
public sealed class ExportSecurityIncidentScopeTests
{
    [Fact]
    public async Task Has_counts_only()
    {
        var incident = SecurityIncidentTests.Notifying(
            SecurityIncidentTests.Office(SecurityIncidentTests.OfficeA, ("CA", 400), ("NV", 20)),
            SecurityIncidentTests.Office(SecurityIncidentTests.OfficeB, ("TX", 180))
        );
        var incidents = new InMemorySecurityIncidentRepository();
        incidents.Incidents.Add(incident);
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);

        var result = await ExportSecurityIncidentScopeHandler.Handle(
            new ExportSecurityIncidentScopeCommand(
                incident.Id,
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            incidents,
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var export = result.Value;
        Assert.Equal(["IncidentId", "OfficeTenantId", "State", "AffectedCount"], export.Headers);
        Assert.Equal(3, export.Rows.Count);
        Assert.Contains(
            export.Rows,
            row => row.SequenceEqual([incident.Id.ToString(), SecurityIncidentTests.OfficeA.ToString(), "CA", "400"])
        );
        Assert.Contains(
            export.Rows,
            row => row.SequenceEqual([incident.Id.ToString(), SecurityIncidentTests.OfficeB.ToString(), "TX", "180"])
        );
        Assert.DoesNotContain(export.Rows.SelectMany(row => row), cell => cell == incident.Title);
        Assert.EndsWith(".csv", export.FileName);
        Assert.DoesNotContain(incident.Title, export.FileName);

        var audit = AuthOperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SecurityIncidentAudit.Exported, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(incident.Id.ToString(), audit.ResourceId);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
    }

    [Fact]
    public async Task Unknown_incident_is_not_found()
    {
        var bus = new FakeMessageBus();

        var result = await ExportSecurityIncidentScopeHandler.Handle(
            new ExportSecurityIncidentScopeCommand(
                Guid.NewGuid(),
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            new InMemorySecurityIncidentRepository(),
            new OrderedUnitOfWork(bus),
            bus,
            CancellationToken.None
        );

        Assert.Equal(SecurityIncidentErrors.NotFound, result.Error);
        Assert.Empty(bus.Published);
    }
}
