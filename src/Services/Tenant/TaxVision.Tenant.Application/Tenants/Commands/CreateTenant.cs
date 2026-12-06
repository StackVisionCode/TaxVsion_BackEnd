using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using BuildingBlocks.Caching;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using Wolverine;

namespace TaxVision.Tenant.Application.Tenants.Commands;

public sealed record CreateTenantCommand(
    string Name,
    string Subdomain,
    string AdminEmail,
    string DefaultTimeZoneId,
    PlatformOperatorStamp? Operator = null
);

public sealed record CreateTenantResponse(
    Guid Id,
    string Name,
    string Subdomain,
    string DefaultTimeZoneId,
    string AdminActivationToken,
    DateTime AdminInvitationExpiresAtUtc
);

// Estado y versión solo los llena el directorio M2M; en las demás respuestas no se serializan.
public sealed record TenantResponse(
    Guid Id,
    string Name,
    string Subdomain,
    string DefaultTimeZoneId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsActive = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Version = null
);

public static class CreateTenantHandler
{
    public static async Task<Result<CreateTenantResponse>> Handle(
        CreateTenantCommand cmd,
        ITenantRepository repo,
        IAuthInvitationTokenReferenceClient tokenReferenceClient,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ICacheService cache,
        ILogger<CreateTenantCommand> logger,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var adminEmail = cmd.AdminEmail.Trim().ToLowerInvariant();
        if (
            !MailAddress.TryCreate(adminEmail, out var parsedEmail)
            || !string.Equals(parsedEmail.Address, adminEmail, StringComparison.OrdinalIgnoreCase)
        )
        {
            return Result.Failure<CreateTenantResponse>(new Error("Tenant.AdminEmail", "Admin email is invalid."));
        }

        // Misma lista base que el onboarding: ni desde la consola se toma un nombre reservado.
        if (ReservedSubdomainNames.IsReserved(cmd.Subdomain))
        {
            return Result.Failure<CreateTenantResponse>(
                new Error("Tenant.SubdomainReserved", "This subdomain is reserved and cannot be used.")
            );
        }

        if (await repo.SubDomainExistsAsync(cmd.Subdomain, ct))
        {
            return Result.Failure<CreateTenantResponse>(
                new Error("Tenant.SubdomainConflict", "Subdomain already exists.")
            );
        }

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var result = Domain.Tenant.Create(cmd.Name, cmd.Subdomain, cmd.DefaultTimeZoneId, nowUtc);
        if (result.IsFailure)
        {
            return Result.Failure<CreateTenantResponse>(result.Error);
        }

        var tenant = result.Value;
        var activationToken = ToBase64Url(RandomNumberGenerator.GetBytes(32));
        var activationTokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(activationToken)));
        var invitationExpiresAtUtc = nowUtc.AddDays(7);

        // Fase 18 — depositar el raw token en Auth ANTES de persistir/publicar: si Auth no está
        // disponible, se aborta sin efectos secundarios (nada de tenant a medio crear), mismo
        // criterio de "detener antes de comprometer estado" que el resto del plan de PayFlow.
        // TEN-7: si después falla el guardado, la referencia queda sin dueño en Auth, pero es de un solo uso
        // y vence en 30 s: no hace falta moverla a un evento.
        var tokenReferenceResult = await tokenReferenceClient.StoreAsync(activationToken, ct);
        if (tokenReferenceResult.IsFailure)
            return Result.Failure<CreateTenantResponse>(tokenReferenceResult.Error);

        // Alta directa de un operador: sin el correo del administrador (es dato de la oficina).
        var audit = TenantOperatorAudit.Build(
            cmd.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.TenantCreated, "Tenant", tenant.Id.ToString())
            {
                TargetTenantId = tenant.Id,
                After = new { subdomain = tenant.SubDomain, timeZone = tenant.DefaultTimeZoneId },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<CreateTenantResponse>(audit.Error);

        await repo.AddAsync(tenant, ct);
        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(
            new TenantCreatedIntegrationEvent
            {
                NewTenantId = tenant.Id,
                TenantId = tenant.Id,
                Name = tenant.Name,
                SubDomain = tenant.SubDomain,
                Kind = TenantKind.Customer.ToString(),
                DefaultTimeZoneId = tenant.DefaultTimeZoneId,
                AdminEmail = adminEmail,
                AdminInvitationTokenHash = activationTokenHash,
                AdminInvitationTokenReference = tokenReferenceResult.Value,
                AdminInvitationExpiresAtUtc = invitationExpiresAtUtc,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        try
        {
            await TenantListCache.InvalidateAsync(cache, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Tenant list cache invalidation failed for tenant {TenantId}.", tenant.Id);
        }

        return Result.Success(
            new CreateTenantResponse(
                tenant.Id,
                tenant.Name,
                tenant.SubDomain,
                tenant.DefaultTimeZoneId,
                activationToken,
                invitationExpiresAtUtc
            )
        );
    }

    private static string ToBase64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
