using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Application.Layouts;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Scribe.Application.Templates.Commands.SetDispatchScope;

/// <summary><paramref name="Scope"/> null suelta el override y devuelve la decision al layout.</summary>
public sealed record SetTemplateDispatchScopeCommand(
    string TemplateKey,
    string? Scope,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record SetTemplateDispatchScopeResult(string TemplateKey, string EffectiveScope, bool IsOverridden);

/// <summary>
/// Fija a mano el carril de una plantilla. Solo PlatformAdmin: el carril decide desde que buzon sale el
/// correo, y eso vale para todas las oficinas a la vez.
///
/// <para>El ajuste solo puede restringir la política declarada de la clave (03 §4.4): <c>System</c> siempre (una
/// <c>OfficePreferred</c> pasa a salir por el sistema con la marca de la oficina); <c>TenantPreferred</c> solo en una
/// clave <c>OfficePreferred</c>. Una clave fuera del catálogo usa la política que deduce su layout.</para>
/// </summary>
public static class SetTemplateDispatchScopeHandler
{
    private const string TenantLayoutKey = "tenant-base";

    public static async Task<Result<SetTemplateDispatchScopeResult>> Handle(
        SetTemplateDispatchScopeCommand command,
        IEmailTemplateRepository templates,
        IEmailLayoutRepository layouts,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TemplateKeyPolicy keyPolicy,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var keyResult = TemplateKey.Create(command.TemplateKey);
        if (keyResult.IsFailure)
            return Result.Failure<SetTemplateDispatchScopeResult>(keyResult.Error);

        // Solo plantillas de plataforma (TenantId null): un override por oficina no existe, el carril
        // es de la plantilla.
        var templateResult = await templates.GetByKeyAsync(keyResult.Value, tenantId: null, ct);
        if (templateResult.IsFailure)
            return Result.Failure<SetTemplateDispatchScopeResult>(templateResult.Error);

        var template = templateResult.Value;
        var layoutKey = await ResolvePublishedLayoutKeyAsync(template, layouts, ct);

        var declared =
            keyPolicy.SenderPolicyFor(keyResult.Value)
            ?? (layoutKey == TenantLayoutKey ? SenderPolicy.OfficePreferred : SenderPolicy.SystemOnly);
        if (!DispatchScopeOverrideRule.IsAllowed(declared, command.Scope))
            return Result.Failure<SetTemplateDispatchScopeResult>(
                new Error(
                    "EmailTemplate.DispatchScopeNotAllowed",
                    "The lane can only restrict this template's sender policy; it cannot send it through an office mailbox."
                )
            );

        // V2-F2-L09: el registro se arma antes de tocar la plantilla y sale después de guardar.
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.TemplateDispatchScopeChanged,
            ScribeOperatorAudit.EmailTemplateResource,
            template.Id.ToString(),
            new { templateKey = keyResult.Value.Value, dispatchScopeOverride = template.DispatchScopeOverride },
            new { templateKey = keyResult.Value.Value, dispatchScopeOverride = command.Scope }
        );
        if (audit.IsFailure)
            return Result.Failure<SetTemplateDispatchScopeResult>(audit.Error);

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var applied = template.OverrideDispatchScope(command.Scope, command.ActorUserId, nowUtc);
        if (applied.IsFailure)
            return Result.Failure<SetTemplateDispatchScopeResult>(applied.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);

        var effective =
            DispatchScopeOverrideRule.Effective(declared, command.Scope) == SenderPolicy.OfficePreferred
                ? DispatchScopes.TenantPreferred
                : DispatchScopes.System;
        return Result.Success(
            new SetTemplateDispatchScopeResult(keyResult.Value.Value, effective, command.Scope is not null)
        );
    }

    /// <summary>
    /// El layout de la version publicada. Sin version publicada no hay layout que contradecir, asi que
    /// la validacion no aplica y el override entra igual.
    /// </summary>
    private static async Task<string?> ResolvePublishedLayoutKeyAsync(
        Domain.Templates.EmailTemplate template,
        IEmailLayoutRepository layouts,
        CancellationToken ct
    )
    {
        var published = template.Versions.FirstOrDefault(v => v.Status == Domain.EmailVersionStatus.Published);
        if (published is null || published.LayoutId is null)
            return null;

        var layout = await layouts.GetByIdAsync(published.LayoutId.Value, ct);
        return layout.IsSuccess ? layout.Value.LayoutKey.Value : null;
    }
}
