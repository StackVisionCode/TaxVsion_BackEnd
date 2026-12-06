using System.Globalization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Incidents;

public sealed record ListSecurityIncidentsQuery(SecurityIncidentStatus? Status = null);

public sealed record GetSecurityIncidentQuery(Guid IncidentId);

public sealed record ExportSecurityIncidentScopeCommand(
    Guid IncidentId,
    Guid RequestedByUserId,
    PlatformOperatorStamp? Operator = null
);

public static class ListSecurityIncidentsHandler
{
    public static async Task<IReadOnlyList<SecurityIncidentSummary>> Handle(
        ListSecurityIncidentsQuery query,
        ISecurityIncidentRepository incidents,
        CancellationToken ct
    ) => (await incidents.ListAsync(query.Status, ct)).Select(SecurityIncidentSummary.From).ToList();
}

public static class GetSecurityIncidentHandler
{
    public static async Task<Result<SecurityIncidentDetail>> Handle(
        GetSecurityIncidentQuery query,
        ISecurityIncidentRepository incidents,
        CancellationToken ct
    ) =>
        await incidents.GetAsync(query.IncidentId, ct) is { } incident
            ? Result.Success(SecurityIncidentDetail.From(incident))
            : Result.Failure<SecurityIncidentDetail>(SecurityIncidentErrors.NotFound);
}

/// <summary>
/// CSV de conteos por oficina y estado: ni título, ni resumen, ni nombres. Lectura sensible: se registra en la
/// auditoría antes de entregar el archivo.
/// </summary>
public static class ExportSecurityIncidentScopeHandler
{
    public static readonly IReadOnlyList<string> Headers = ["IncidentId", "OfficeTenantId", "State", "AffectedCount"];

    public static async Task<Result<SecurityIncidentScopeExport>> Handle(
        ExportSecurityIncidentScopeCommand command,
        ISecurityIncidentRepository incidents,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var incident = await incidents.GetAsync(command.IncidentId, ct);
        if (incident is null)
            return Result.Failure<SecurityIncidentScopeExport>(SecurityIncidentErrors.NotFound);

        var rows = incident
            .Offices.OrderBy(office => office.OfficeTenantId)
            .SelectMany(office =>
                office.AffectedByState.Counts.Select(count =>
                    (IReadOnlyList<string?>)
                        [
                            incident.Id.ToString(),
                            office.OfficeTenantId.ToString(),
                            count.Key,
                            count.Value.ToString(CultureInfo.InvariantCulture),
                        ]
                )
            )
            .ToList();

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                SecurityIncidentAudit.Exported,
                SecurityIncidentAudit.Resource,
                incident.Id.ToString()
            )
            {
                IsSensitiveRead = true,
                After = new { rowCount = rows.Count, officeCount = incident.Offices.Count },
            }
        );
        if (record.IsFailure)
            return Result.Failure<SecurityIncidentScopeExport>(record.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(
            new SecurityIncidentScopeExport(Headers, rows, $"security-incident-{incident.Id:N}-scope.csv")
        );
    }
}
