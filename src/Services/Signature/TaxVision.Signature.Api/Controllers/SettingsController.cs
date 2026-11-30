using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Signature.Api.Requests;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Limits;
using TaxVision.Signature.Application.Settings;
using TaxVision.Signature.Application.Settings.Commands.UpdateSettings;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Settings;
using Wolverine;

namespace TaxVision.Signature.Api.Controllers;

[ApiController]
[Route("signature/settings")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class SettingsController(
    ITenantSignatureSettingsRepository repository,
    ISignatureLimitsResolver limits,
    IMessageBus bus
) : ControllerBase
{
    [HttpGet]
    [HasPermission(SignaturePermissions.SettingsManage)]
    [RateLimit("signature.f.settings_read")]
    [ProducesResponseType(typeof(TenantSignatureSettingsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var settings = await repository.GetByTenantIdAsync(tenantId, ct);
        if (settings is null)
            return NotFound();

        var policy = await limits.ResolveAsync(tenantId, ct);
        return Ok(TenantSignatureSettingsResponse.From(settings, policy));
    }

    /// <summary>
    /// Reemplaza la configuración completa del tenant (semántica PUT). El tenant admin
    /// puede ajustar canales de verificación, expiración de tokens, recordatorios,
    /// generación de certificado, límites de documentos y la purga. Los años de retención se ignoran: los
    /// fija la oficina en Cumplimiento. El TenantId se toma exclusivamente del JWT.
    /// </summary>
    [HttpPut]
    [HasPermission(SignaturePermissions.SettingsManage)]
    [RateLimit("signature.g.settings_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update([FromBody] UpdateSignatureSettingsBody body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        // Parse allowed channels bitmask from the string list.
        VerificationChannel allowedMask = VerificationChannel.None;
        foreach (var name in body.AllowedVerificationChannels)
        {
            if (
                !Enum.TryParse<VerificationChannel>(name, ignoreCase: true, out var ch)
                || ch == VerificationChannel.None
            )
                return BadRequest(
                    new Error("Signature.Settings.InvalidChannel", $"Unknown verification channel: '{name}'.")
                );
            allowedMask |= ch;
        }

        if (allowedMask == VerificationChannel.None)
            return BadRequest(
                new Error("Signature.Settings.NoChannels", "At least one verification channel must be specified.")
            );

        if (
            !Enum.TryParse<VerificationChannel>(
                body.DefaultVerificationChannel,
                ignoreCase: true,
                out var defaultChannel
            )
            || defaultChannel == VerificationChannel.None
        )
            return BadRequest(
                new Error(
                    "Signature.Settings.InvalidChannel",
                    $"Unknown verification channel: '{body.DefaultVerificationChannel}'."
                )
            );

        // Formato de fecha del estampado si vino en el body. Valor inválido = 400.
        DateStampFormat? dateStampFormat = null;
        if (body.DateStampFormat is { Length: > 0 } rawDateFormat)
        {
            if (!Enum.TryParse<DateStampFormat>(rawDateFormat, ignoreCase: true, out var parsedDateFormat))
                return BadRequest(
                    new Error(
                        "Signature.Settings.DateStampFormatInvalid",
                        "DateStampFormat must be 'MonthDayYear', 'DayMonthYear' or 'IsoDate'."
                    )
                );
            dateStampFormat = parsedDateFormat;
        }

        var footerMode = FooterModeInput.Parse(body.FooterMode, FooterModeInput.SettingsInvalid);
        if (footerMode.IsFailure)
            return BadRequest(footerMode.Error);

        // F7 — parsea el Kind si vino en el body. Valor inválido = 400.
        PartialCopyAudienceKind? audienceKind = null;
        if (body.PartialCopyDefaultAudienceKind is { Length: > 0 } raw)
        {
            if (!Enum.TryParse<PartialCopyAudienceKind>(raw, ignoreCase: true, out var parsed))
                return BadRequest(
                    new
                    {
                        error = "Signature.Settings.PartialCopyAudienceKindInvalid",
                        message = "PartialCopyDefaultAudienceKind must be 'All' or 'Specific'.",
                    }
                );
            audienceKind = parsed;
        }

        var cmd = new UpdateSignatureSettingsCommand(
            tenantId,
            userId,
            allowedMask,
            defaultChannel,
            body.DefaultTokenExpirationHours,
            body.RemindersEnabledByDefault,
            body.DefaultReminderIntervalHours,
            body.GenerateCertificateByDefault,
            body.AllowEmployeeOwnSignature,
            body.DocumentLimits.MaxPdfBytes,
            body.DocumentLimits.MaxPagesPerDocument,
            body.RetentionPolicy.AllowPurge,
            body.SendPartialCopyDefault,
            audienceKind,
            body.SendSealedDocumentDefault,
            body.ExpirationEnabledByDefault,
            body.SendCertificateToSignersDefault,
            body.RequiresConsentByDefault,
            body.Delivery is { } delivery
                ? new DeliveryPolicyInput(
                    delivery.LinkLifetimeDays,
                    delivery.AllowPublicReissue,
                    delivery.AttachDocuments,
                    delivery.MaxAttachmentBytes
                )
                : null,
            body.ShowSignatureFrame,
            dateStampFormat,
            footerMode.Value
        );

        var result = await bus.InvokeAsync<Result>(cmd, ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
