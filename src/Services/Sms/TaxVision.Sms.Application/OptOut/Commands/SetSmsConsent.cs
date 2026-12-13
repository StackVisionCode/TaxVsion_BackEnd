using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Sms.Application.Abstractions;
using TaxVision.Sms.Application.OptOut.Queries;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.ValueObjects;

namespace TaxVision.Sms.Application.OptOut.Commands;

/// <summary>Acción de consentimiento manual desde el CRM (admin, <c>sms.manage</c>).</summary>
public enum SmsConsentAction
{
    OptOut = 0,
    OptIn,
}

/// <summary>
/// Gestión manual del consentimiento de un cliente (sin esperar al STOP/START entrante). Misma lógica
/// de dominio que el webhook inbound (find-or-create + OptOut/OptIn), pero disparada por un admin del
/// tenant con <c>(customerId, phone)</c> conocidos. El teléfono lo valida el VO. Idempotente.
/// </summary>
public sealed record SetSmsConsentCommand(
    Guid TenantId,
    Guid CustomerId,
    string Phone,
    SmsConsentAction Action,
    // CA-06: quién da el alta y la prueba nueva (texto aceptado y evidencia opcional).
    Guid ActorUserId = default,
    string? DisclosureText = null,
    string? Evidence = null
);

public static class SetSmsConsentHandler
{
    private const string ManualKeyword = "manual";

    public static async Task<Result<SmsOptOutSummaryResponse>> Handle(
        SetSmsConsentCommand command,
        ISmsOptOutRepository optOuts,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var phoneResult = PhoneE164.Create(command.Phone);
        if (phoneResult.IsFailure)
            return Result.Failure<SmsOptOutSummaryResponse>(phoneResult.Error);
        var phone = phoneResult.Value;
        // CA-06: el alta manual pide prueba nueva; se valida antes de tocar filas.
        if (command.Action == SmsConsentAction.OptIn)
        {
            var proof = SmsOptOut.ValidateStaffOptIn(command.ActorUserId, command.DisclosureText, command.Evidence);
            if (proof.IsFailure)
                return Result.Failure<SmsOptOutSummaryResponse>(proof.Error);
        }

        // D-SMS-2: la acción manual cambia todas las filas del número en la oficina (el gate es por número).
        var nowUtc = DateTime.UtcNow;
        var rows = (await optOuts.ListByTenantAndPhoneAsync(command.TenantId, phone.Value, ct)).ToList();
        var optOut = rows.FirstOrDefault(o => o.CustomerId == command.CustomerId);
        if (optOut is null)
        {
            optOut = SmsOptOut.CreateSubscribed(command.TenantId, command.CustomerId, phone, nowUtc);
            await optOuts.AddAsync(optOut, ct);
            rows.Add(optOut);
        }

        foreach (var row in rows)
        {
            var applied =
                command.Action == SmsConsentAction.OptOut
                    ? row.OptOut(ManualKeyword, nowUtc)
                    : row.OptInByStaff(command.ActorUserId, command.DisclosureText, command.Evidence, nowUtc);
            if (applied.IsFailure)
                return Result.Failure<SmsOptOutSummaryResponse>(applied.Error);
        }

        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(
            new SmsOptOutSummaryResponse(
                optOut.CustomerId,
                optOut.PhoneE164,
                optOut.Status,
                optOut.LastKeyword,
                optOut.OptedOutAtUtc,
                optOut.OptedInAtUtc,
                optOut.UpdatedAtUtc
            )
        );
    }
}
