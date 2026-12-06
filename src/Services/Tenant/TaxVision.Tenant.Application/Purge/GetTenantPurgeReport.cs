using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain.Purge;

namespace TaxVision.Tenant.Application.Purge;

public sealed record TenantPurgeStepReport(
    string Service,
    string Module,
    bool Completed,
    DateTime? CompletedAtUtc,
    long? DeletedRecords,
    int? DeletedFiles,
    IReadOnlyList<string> RetainedLegalExceptions
);

/// <summary>Informe de la purga de una oficina para la consola: estado por servicio, intentos y excepciones legales.</summary>
public sealed record TenantPurgeReport(
    Guid TenantId,
    string Status,
    DateTime RequestedAtUtc,
    DateTime LastRequestedAtUtc,
    int Attempts,
    DateTime? CompletedAtUtc,
    DateTime? StalledAtUtc,
    IReadOnlyList<TenantPurgeStepReport> Steps
);

/// <summary>V2-F5-L10: informe de la saga. 404 si la oficina no existe o aún no se pidió su purga.</summary>
public sealed record GetTenantPurgeReportQuery(Guid TenantId);

public static class GetTenantPurgeReportHandler
{
    public static readonly Error NotFound = new(
        "TenantPurge.NotFound",
        "The purge of this office has not been requested."
    );

    public static async Task<Result<TenantPurgeReport>> Handle(
        GetTenantPurgeReportQuery query,
        ITenantRepository tenants,
        ITenantPurgeRunRepository runs,
        CancellationToken ct
    )
    {
        var tenant = await tenants.GetByIdAsync(query.TenantId, ct);
        if (tenant is null || tenant.Kind != BuildingBlocks.Tenancy.TenantKind.Customer)
            return Result.Failure<TenantPurgeReport>(new Error("Tenant.NotFound", "Tenant does not exist."));

        var run = await runs.GetByTenantAsync(query.TenantId, ct);
        return run is null ? Result.Failure<TenantPurgeReport>(NotFound) : Result.Success(From(run));
    }

    private static TenantPurgeReport From(TenantPurgeRun run) =>
        new(
            run.TenantId,
            run.Status.ToString(),
            run.RequestedAtUtc,
            run.LastRequestedAtUtc,
            run.Attempts,
            run.CompletedAtUtc,
            run.StalledAtUtc,
            run.Steps.OrderBy(s => s.Service, StringComparer.Ordinal)
                .Select(s => new TenantPurgeStepReport(
                    s.Service,
                    TenantPurgeParticipants.ModuleOf(s.Service),
                    s.IsCompleted,
                    s.CompletedAtUtc,
                    s.DeletedRecords,
                    s.DeletedFiles,
                    s.RetainedLegalExceptions?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? []
                ))
                .ToArray()
        );
}
