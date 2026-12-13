using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using TaxVision.Customer.Application.Abstractions;

namespace TaxVision.Customer.Application.Employees.Consumers;

/// <summary>
/// Alimenta la proyeccion local TenantEmployeeDirectoryEntry desde el ciclo de vida de
/// usuario de Auth. Cierra el gap encontrado en la auditoria del track de chat tipado:
/// AssignPreparerHandler necesita saber si un UserId es realmente un empleado activo
/// del tenant antes de asignarlo como preparador de un Customer.
/// Los operadores de la oficina de plataforma no se proyectan (DV2-14).
/// </summary>
public static class AuthUserDirectoryConsumer
{
    public static async Task Handle(
        UserRegisteredIntegrationEvent msg,
        ITenantEmployeeDirectoryRepository directory,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (msg.TenantId == PlatformTenant.Id)
            return;

        using var _ = correlation.Push(
            string.IsNullOrWhiteSpace(msg.CorrelationId) ? msg.EventId.ToString("N") : msg.CorrelationId
        );

        await directory.UpsertAsync(msg.UserId, msg.TenantId, msg.ActorType, isActive: true, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public static async Task Handle(
        UserDeactivatedIntegrationEvent msg,
        ITenantEmployeeDirectoryRepository directory,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (msg.TenantId == PlatformTenant.Id)
            return;

        using var _ = correlation.Push(
            string.IsNullOrWhiteSpace(msg.CorrelationId) ? msg.EventId.ToString("N") : msg.CorrelationId
        );

        await directory.MarkInactiveAsync(msg.UserId, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public static async Task Handle(
        UserReactivatedIntegrationEvent msg,
        ITenantEmployeeDirectoryRepository directory,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (msg.TenantId == PlatformTenant.Id)
            return;

        using var _ = correlation.Push(
            string.IsNullOrWhiteSpace(msg.CorrelationId) ? msg.EventId.ToString("N") : msg.CorrelationId
        );

        await directory.MarkActiveAsync(msg.UserId, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>Dar o quitar el rol de administrador cambia el tipo; la actividad no la decide este evento.</summary>
    public static async Task Handle(
        UserRolesChangedIntegrationEvent msg,
        ITenantEmployeeDirectoryRepository directory,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (msg.TenantId == PlatformTenant.Id || string.IsNullOrWhiteSpace(msg.ActorType))
            return;

        using var _ = correlation.Push(
            string.IsNullOrWhiteSpace(msg.CorrelationId) ? msg.EventId.ToString("N") : msg.CorrelationId
        );

        var entry = await directory.GetByUserIdAsync(msg.UserId, ct);
        if (entry is null || entry.ActorType == msg.ActorType)
            return;

        entry.UpdateActorType(msg.ActorType);
        await unitOfWork.SaveChangesAsync(ct);
    }
}
