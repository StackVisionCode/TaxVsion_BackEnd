using System.Security.Cryptography;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Platform.Events;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Attestations;

/// <summary>Pide la firma de la versión indicada a cada operador activo que no la firmó (una solicitud por pedido).</summary>
public sealed record RequestPendingAttestationsCommand(Guid NoticeVersionId, Guid RequestId, string CorrelationId);

/// <summary>Barrido de solicitudes: una unidad por operador, cada una en su transacción con outbox.</summary>
public interface IOperatorAttestationRequestJob
{
    Task RunAsync(RequestPendingAttestationsCommand command, CancellationToken ct);
}

public static class RequestPendingAttestationsHandler
{
    public static Task Handle(
        RequestPendingAttestationsCommand command,
        IOperatorAttestationRequestJob job,
        CancellationToken ct
    ) => job.RunAsync(command, ct);
}

/// <summary>Al publicar: el aviso sale al fanout (sin texto) y se piden las firmas pendientes.</summary>
public static class OperatorNoticePublishedDomainEventHandler
{
    public static (OperatorNoticePublishedIntegrationEvent, RequestPendingAttestationsCommand) Handle(
        OperatorNoticePublished published,
        BuildingBlocks.Common.ICorrelationContext correlation
    ) =>
        (
            new OperatorNoticePublishedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                NoticeVersionId = published.NoticeVersionId,
                Version = published.Version,
                PublishedAtUtc = published.AtUtc,
                CorrelationId = correlation.CorrelationId,
            },
            new RequestPendingAttestationsCommand(
                published.NoticeVersionId,
                published.NoticeVersionId,
                correlation.CorrelationId
            )
        );
}

/// <summary>Reglas del barrido, sin infraestructura.</summary>
public static class RequestPendingAttestations
{
    /// <summary>Operadores activos que todavía no firmaron la versión.</summary>
    public static async Task<IReadOnlyList<Guid>> PendingAsync(
        Guid noticeVersionId,
        IBreakGlassAccounts operators,
        IOperatorAttestationRepository attestations,
        CancellationToken ct
    )
    {
        var pending = new List<Guid>();
        foreach (var userId in await operators.GetActiveOperatorIdsAsync(ct))
            if (!await attestations.ExistsAsync(userId, noticeVersionId, ct))
                pending.Add(userId);
        return pending;
    }

    /// <summary>
    /// Publica la solicitud si el operador sigue sin firmar. El id del evento sale del pedido y del operador: una
    /// unidad reintentada repite el mismo id y Notification no manda un segundo correo.
    /// </summary>
    public static async Task<bool> RequestAsync(
        Guid userId,
        OperatorNoticeVersion notice,
        Guid requestId,
        IOperatorAttestationRepository attestations,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        if (notice.Version is not { } version || await attestations.ExistsAsync(userId, notice.Id, ct))
            return false;

        await bus.PublishAsync(
            new OperatorAttestationRequestedIntegrationEvent
            {
                EventId = EventIdFor(requestId, userId),
                TenantId = PlatformTenant.Id,
                UserId = userId,
                NoticeVersionId = notice.Id,
                NoticeVersion = version,
                CorrelationId = correlationId,
            }
        );
        return true;
    }

    private static Guid EventIdFor(Guid requestId, Guid userId)
    {
        var hash = MD5.HashData([.. requestId.ToByteArray(), .. userId.ToByteArray()]);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash);
    }
}
