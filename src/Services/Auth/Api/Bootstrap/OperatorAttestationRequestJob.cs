using BuildingBlocks.Jobs;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>
/// Pide la firma del aviso a cada operador pendiente (DV2-22): una unidad por operador, cada una en su transacción
/// con outbox. Con la bandera apagada no pide nada.
/// </summary>
public sealed class OperatorAttestationRequestJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PlatformAttestationOptions> options,
    ILogger<OperatorAttestationRequestJob> logger
) : IOperatorAttestationRequestJob
{
    public async Task RunAsync(RequestPendingAttestationsCommand command, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation(
                "Operator notice {NoticeVersionId}: signature requests skipped, attestations are turned off.",
                command.NoticeVersionId
            );
            return;
        }

        IReadOnlyList<Guid> pending;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var notices = scope.ServiceProvider.GetRequiredService<IOperatorNoticeRepository>();
            var current = await notices.GetCurrentAsync(ct);
            // Si ya hay una versión más nueva, la pide su propia publicación.
            if (current is null || current.Id != command.NoticeVersionId)
                return;
            pending = await RequestPendingAttestations.PendingAsync(
                current.Id,
                scope.ServiceProvider.GetRequiredService<IBreakGlassAccounts>(),
                scope.ServiceProvider.GetRequiredService<IOperatorAttestationRepository>(),
                ct
            );
        }
        if (pending.Count == 0)
            return;

        var sent = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            pending,
            async (userId, unit, token) =>
            {
                unit.Services.GetRequiredService<TenantContext>().SetTenant(PlatformTenant.Id);
                var notice = await unit
                    .Services.GetRequiredService<IOperatorNoticeRepository>()
                    .GetAsync(command.NoticeVersionId, token);
                if (notice is null)
                    return false;
                return await RequestPendingAttestations.RequestAsync(
                    userId,
                    notice,
                    command.RequestId,
                    unit.Services.GetRequiredService<IOperatorAttestationRepository>(),
                    unit.Outbox,
                    command.CorrelationId,
                    token
                );
            },
            logger,
            ct
        );
        logger.LogInformation(
            "Operator notice {NoticeVersionId}: {Requested} signature request(s) sent.",
            command.NoticeVersionId,
            sent.Committed
        );
    }
}
