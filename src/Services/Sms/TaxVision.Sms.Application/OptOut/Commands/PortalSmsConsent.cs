using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Sms.Application.Abstractions;
using TaxVision.Sms.Domain.OptOut;

namespace TaxVision.Sms.Application.OptOut.Commands;

/// <summary>PB-13: si alguno de los números del cliente tiene un STOP en la oficina.</summary>
public sealed record PortalSmsStopResponse(bool OptedOut);

/// <summary>PB-13: el portal pregunta si el cliente mandó STOP (el cliente sale del token).</summary>
public sealed record GetPortalSmsStopQuery(Guid TenantId, Guid CustomerId);

/// <summary>
/// PB-13 (CA-06): el cliente vuelve a aceptar los SMS desde el portal tras un STOP. Pide el texto que se le mostró y
/// queda quién fue (el propio cliente).
/// </summary>
public sealed record ResumePortalSmsCommand(Guid TenantId, Guid CustomerId, Guid UserId, string? DisclosureText);

public static class GetPortalSmsStopHandler
{
    public static async Task<PortalSmsStopResponse> Handle(
        GetPortalSmsStopQuery query,
        ISmsOptOutRepository optOuts,
        CancellationToken ct
    )
    {
        foreach (var phone in await PortalSmsPhones.OfCustomerAsync(query.TenantId, query.CustomerId, optOuts, ct))
            if (await optOuts.IsPhoneOptedOutAsync(query.TenantId, phone, ct))
                return new(true);
        return new(false);
    }
}

public static class ResumePortalSmsHandler
{
    public const string PortalEvidence = "Customer portal";

    public static async Task<Result<PortalSmsStopResponse>> Handle(
        ResumePortalSmsCommand command,
        ISmsOptOutRepository optOuts,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var proof = SmsOptOut.ValidateStaffOptIn(command.UserId, command.DisclosureText, PortalEvidence);
        if (proof.IsFailure)
            return Result.Failure<PortalSmsStopResponse>(proof.Error);

        // El STOP es del número en la oficina (D-SMS-2): se levanta en todas sus filas con la misma prueba.
        var nowUtc = DateTime.UtcNow;
        var changed = false;
        foreach (var phone in await PortalSmsPhones.OfCustomerAsync(command.TenantId, command.CustomerId, optOuts, ct))
        foreach (var row in await optOuts.ListByTenantAndPhoneAsync(command.TenantId, phone, ct))
        {
            if (!row.IsOptedOut)
                continue;
            var applied = row.OptInByStaff(command.UserId, command.DisclosureText, PortalEvidence, nowUtc);
            if (applied.IsFailure)
                return Result.Failure<PortalSmsStopResponse>(applied.Error);
            changed = true;
        }

        if (changed)
            await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(new PortalSmsStopResponse(false));
    }
}

// Los números del cliente que Sms conoce: los de sus filas de consentimiento (el STOP entrante se guarda con el
// cliente del último envío a ese número).
internal static class PortalSmsPhones
{
    public static async Task<IReadOnlyList<string>> OfCustomerAsync(
        Guid tenantId,
        Guid customerId,
        ISmsOptOutRepository optOuts,
        CancellationToken ct
    ) =>
        [
            .. (await optOuts.ListByTenantAndCustomerAsync(tenantId, customerId, ct))
                .Select(o => o.PhoneE164)
                .Distinct(StringComparer.Ordinal),
        ];
}
