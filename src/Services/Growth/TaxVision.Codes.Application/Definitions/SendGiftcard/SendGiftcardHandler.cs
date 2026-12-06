using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Codes.Application.Definitions.SendGiftcard;

/// <summary>
/// Pide enviar una giftcard por correo. Sin código se usa el guardado cifrado; si el administrador lo escribe, se
/// verifica que corresponda a ESA giftcard antes de publicar nada (no se puede mandar un código ajeno ni inventado
/// con el membrete de una tarjeta real). Solo giftcards de plataforma activas.
/// </summary>
public sealed record SendGiftcardCommand(
    Guid CodeDefinitionId,
    // Vacío: se envía el código guardado cifrado.
    string? Code,
    string RecipientEmail,
    string? RecipientName,
    string? PersonalMessage,
    Guid ActorUserId,
    // Motivo del operador (10–500); null solo fuera de la consola.
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Lo necesario para armar el evento de envío; el controlador lo publica por el outbox.</summary>
public sealed record SendGiftcardReceipt(
    string ValueLabel,
    string Code,
    DateTime? ExpiresAtUtc,
    string RecipientEmail,
    string? RecipientName,
    string? PersonalMessage,
    // P30: zona comercial en la que vence; null si no vence.
    string? ExpiresTimeZoneId = null
);

public static class SendGiftcardHandler
{
    private const int MaxMessageLength = 500;

    /// <summary>
    /// Con sello de operador devuelve además el registro de auditoría, sin datos del destinatario; Wolverine lo
    /// publica en cascada.
    /// </summary>
    public static async Task<(
        Result<SendGiftcardReceipt> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        SendGiftcardCommand command,
        ICodeDefinitionRepository definitions,
        ICodeTokenHasher hasher,
        ICodeTokenVault vault,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        var result = await SendAsync(command, definitions, hasher, vault, timeProvider, ct);
        if (result.IsFailure)
            return (result, null);

        var audit = CodesOperatorAudit.Build(
            command.Operator,
            CodesOperatorAudit.GiftcardSent,
            CodesOperatorAudit.CodeDefinitionResource,
            command.CodeDefinitionId.ToString(),
            after: new { result.Value.ExpiresAtUtc },
            reason: command.Reason
        );
        return audit.IsFailure ? (Result.Failure<SendGiftcardReceipt>(audit.Error), null) : (result, audit.Value);
    }

    private static async Task<Result<SendGiftcardReceipt>> SendAsync(
        SendGiftcardCommand command,
        ICodeDefinitionRepository definitions,
        ICodeTokenHasher hasher,
        ICodeTokenVault vault,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        if (command.CodeDefinitionId == Guid.Empty || command.ActorUserId == Guid.Empty)
            return Fail("Codes.SendGiftcard.InvalidRequest", "The gift card and the actor are required.");

        var reason = CodesOperatorAudit.RequireReason(command.Operator, command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SendGiftcardReceipt>(reason.Error);

        var email = command.RecipientEmail?.Trim() ?? string.Empty;
        if (!IsPlausibleEmail(email))
            return Fail("Codes.SendGiftcard.InvalidEmail", "Enter a valid recipient email.");

        var message = string.IsNullOrWhiteSpace(command.PersonalMessage) ? null : command.PersonalMessage.Trim();
        if (message is { Length: > MaxMessageLength })
            return Fail(
                "Codes.SendGiftcard.MessageTooLong",
                $"The message cannot exceed {MaxMessageLength} characters."
            );

        var definition = await definitions.GetOwnedByIdAsync(PlatformTenant.Id, command.CodeDefinitionId, ct);
        if (definition is null || definition.OwnerScope != CodeOwnerScope.Platform)
            return Fail("Codes.SendGiftcard.NotFound", "The gift card does not exist.");

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        if (definition.Status != CodeDefinitionStatus.Active || definition.ExpiresAtUtc is { } until && until <= nowUtc)
            return Fail("Codes.SendGiftcard.NotActive", "Only an active gift card can be sent.");

        var code = ResolveCode(command.Code, definition, hasher, vault);
        if (code.IsFailure)
            return Result.Failure<SendGiftcardReceipt>(code.Error);

        var rule = definition.RuleVersions.OrderBy(r => r.Version).LastOrDefault();
        var label = ValueLabel(rule);
        if (label is null)
            return Fail("Codes.SendGiftcard.NoBenefit", "The gift card has no discount to send.");

        return Result.Success(
            new SendGiftcardReceipt(
                label,
                code.Value,
                definition.ExpiresAtUtc,
                email,
                string.IsNullOrWhiteSpace(command.RecipientName) ? null : command.RecipientName.Trim(),
                message,
                definition.ExpiresAtUtc is null ? null : CommercialTimeZone.Id
            )
        );
    }

    // Sin código tecleado se usa el guardado; si se teclea, tiene que ser el de esta tarjeta.
    private static Result<string> ResolveCode(
        string? typed,
        CodeDefinition definition,
        ICodeTokenHasher hasher,
        ICodeTokenVault vault
    )
    {
        if (string.IsNullOrWhiteSpace(typed))
        {
            if (definition.ProtectedToken is null)
                return Result.Failure<string>(
                    new Error("Codes.SendGiftcard.CodeNotStored", "This gift card has no stored code. Type the code.")
                );

            var stored = vault.Reveal(definition.ProtectedToken);
            return stored.IsSuccess
                ? stored
                : Result.Failure<string>(
                    new Error("Codes.SendGiftcard.CodeUnreadable", "The stored code cannot be read. Type the code.")
                );
        }

        var hash = hasher.Hash(typed);
        return hash.IsSuccess && hash.Value == definition.CodeHash
            ? Result.Success(typed.Trim().ToUpperInvariant())
            : Result.Failure<string>(
                new Error("Codes.SendGiftcard.CodeMismatch", "That code does not match this gift card.")
            );
    }

    /// <summary>"20% OFF" o "$25 OFF", como se ve en la tarjeta.</summary>
    internal static string? ValueLabel(CodeRuleVersion? rule)
    {
        if (rule is null)
            return null;

        if (rule.Benefit.Percentage is { } pct)
            return $"{pct.Value / 100m:0.##}% OFF";

        if (rule.Benefit.FixedAmount is { } money)
            return $"${money.AmountCents / 100m:0.##} OFF";

        return null;
    }

    private static bool IsPlausibleEmail(string email) =>
        email.Length is >= 5 and <= 254
        && email.Count(c => c == '@') == 1
        && !email.Contains(' ')
        && email.Split('@') is [{ Length: > 0 }, { Length: > 2 } domain]
        && domain.Contains('.')
        && !domain.StartsWith('.')
        && !domain.EndsWith('.');

    private static Result<SendGiftcardReceipt> Fail(string code, string message) =>
        Result.Failure<SendGiftcardReceipt>(new Error(code, message));
}
