using System.Net;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Offices;

public static class PlatformOfficeErrors
{
    public static readonly Error OfficeNotFound = new("Tenant.NotFound", "The office does not exist.");

    public static readonly Error OfficeNotCustomer = new(
        "Platform.OfficeNotCustomer",
        "Only a customer office can be managed from the platform."
    );
}

/// <summary>Piezas comunes de las lecturas y acciones del operador sobre una oficina cliente.</summary>
public static class PlatformOffice
{
    /// <summary>La oficina existe y es de clientes; nunca la de plataforma.</summary>
    public static async Task<Result> RequireCustomerAsync(ITenantRegistry tenants, Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return Result.Failure(PlatformOfficeErrors.OfficeNotCustomer);
        var office = tenantId == Guid.Empty ? null : await tenants.GetByIdAsync(tenantId, ct);
        if (office is null)
            return Result.Failure(PlatformOfficeErrors.OfficeNotFound);
        return office.Kind == TenantKind.Customer
            ? Result.Success()
            : Result.Failure(PlatformOfficeErrors.OfficeNotCustomer);
    }

    public static bool IsStaff(UserActorType actorType) =>
        actorType is UserActorType.TenantAdmin or UserActorType.TenantEmployee;

    /// <summary>Primera letra y dominio, como en la invitación de operadores.</summary>
    public static string MaskEmail(string email) => OperatorInvitationHandlers.MaskEmail(email);

    /// <summary>IP recortada a su red (/24 o /48); nunca la dirección completa.</summary>
    public static string? MaskIp(string? ip) =>
        IPAddress.TryParse(ip, out var address) ? OperatorIpMask.Mask(address) : null;

    /// <summary>Lectura sensible: guarda y publica el registro por el outbox del handler.</summary>
    public static async Task<Result> RecordSensitiveReadAsync(
        PlatformOperatorStamp? stamp,
        PlatformOperatorAction action,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var record = AuthOperatorAudit.Build(stamp, action with { IsSensitiveRead = true });
        if (record.IsFailure)
            return Result.Failure(record.Error);
        if (record.Value is null)
            return Result.Success();

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(record.Value);
        return Result.Success();
    }
}
