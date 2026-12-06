using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Puerta única del acceso comercial por aplicación (Inv. 05). Se llama justo después de
/// <see cref="BillingAccessPolicy"/> en cada punto que emite o renueva una sesión (03 §7.3). Aplica el interruptor de
/// la plataforma: <c>Off</c> no mira, <c>Measure</c> deja pasar y audita lo que habría denegado, <c>Enforce</c> deniega.
/// </summary>
public sealed class ApplicationAccessGate(
    ITenantPlanLimitsStore planLimits,
    IApplicationAccessModeReader modes,
    IMfaRepository mfa,
    IOptions<MfaOptions> mfaOptions,
    AuthAuditTrail audit,
    IOperatorAttestationRequirement attestation,
    ClosedTenantExportWindow? exportWindow = null
)
{
    /// <summary>V2-F5-L12: entrada de solo exportación a una oficina cerrada, en los mismos puntos que esta puerta.</summary>
    public ClosedTenantExportWindow ExportWindow => exportWindow ?? ClosedTenantExportWindow.Disabled;

    public Task<ApplicationAccessMode> ModeAsync(CancellationToken ct) => modes.GetAsync(ct);

    /// <summary>Derecho de la oficina; sin proyección, heredado.</summary>
    public async Task<TenantApplicationAccess> AccessForAsync(Guid tenantId, CancellationToken ct) =>
        (await planLimits.GetAsync(tenantId, ct))?.ApplicationAccess ?? TenantApplicationAccess.Inherited;

    /// <summary>Decisión real de la política, sin mirar el interruptor.</summary>
    public async Task<ApplicationAccessDecision> DecideAsync(User user, SessionSurface surface, CancellationToken ct)
    {
        var application = ClientApplicationResolver.Resolve(surface, user.ActorType);
        if (!ClientApplicationCodes.IsSold(application))
            return ApplicationAccessDecision.Unchecked(application);
        return ApplicationAccessPolicy.Evaluate(application, await AccessForAsync(user.TenantId, ct), DateTime.UtcNow);
    }

    /// <summary>El error con que cortar, o null si la sesión puede seguir. <paramref name="point"/> va a la auditoría.</summary>
    public async Task<Error?> CheckAsync(User user, SessionSurface surface, string point, CancellationToken ct)
    {
        var mode = await modes.GetAsync(ct);
        if (mode == ApplicationAccessMode.Off)
            return null;

        var decision = await DecideAsync(user, surface, ct);
        var denial = await DenialAsync(decision, user, surface, ct);
        if (denial is null || mode == ApplicationAccessMode.Enforce)
            return denial;

        await RecordWouldDenyAsync(
            user.TenantId,
            user.Id,
            ClientApplicationCodes.Code(decision.Application),
            point,
            ct
        );
        return null;
    }

    /// <summary>Cómo aparece la oficina en el selector. Fuera de <c>Enforce</c> nunca sale deshabilitada.</summary>
    public async Task<OfficeApplicationStatus> SelectorStatusAsync(
        User user,
        SessionSurface surface,
        CancellationToken ct
    )
    {
        var mode = await modes.GetAsync(ct);
        if (mode == ApplicationAccessMode.Off)
            return OfficeApplicationStatus.Available;

        var decision = await DecideAsync(user, surface, ct);
        if (decision.Verdict == ApplicationAccessVerdict.Grace)
            return OfficeApplicationStatus.InGrace(decision.GraceEndsAtUtc);

        var denial = await DenialAsync(decision, user, surface, ct);
        return denial is null || mode != ApplicationAccessMode.Enforce
            ? OfficeApplicationStatus.Available
            : OfficeApplicationStatus.NotIncluded(decision, denial);
    }

    /// <summary><c>applicationAccess</c> de la sesión: el estado efectivo con el interruptor aplicado.</summary>
    public async Task<ApplicationAccessView> ViewAsync(User user, SessionSurface surface, CancellationToken ct)
    {
        var mode = await modes.GetAsync(ct);
        var decision = await DecideAsync(user, surface, ct);
        var state = decision.Verdict switch
        {
            _ when mode == ApplicationAccessMode.Off => ApplicationAccessState.Allowed,
            ApplicationAccessVerdict.Allowed => ApplicationAccessState.Allowed,
            ApplicationAccessVerdict.Grace => ApplicationAccessState.Grace,
            _ when mode == ApplicationAccessMode.Enforce => ApplicationAccessState.NotIncluded,
            _ => ApplicationAccessState.Allowed,
        };
        return new ApplicationAccessView(
            ClientApplicationCodes.Code(decision.Application),
            state.ToString(),
            state == ApplicationAccessState.Grace ? decision.GraceEndsAtUtc : null,
            decision.Alternative is { } alternative ? ClientApplicationCodes.Code(alternative) : null
        );
    }

    /// <summary>
    /// Aplicaciones vendidas que la oficina puede usar ahora, con el interruptor aplicado. Fuera de <c>Enforce</c> las
    /// del cliente cuentan siempre como disponibles.
    /// </summary>
    public async Task<IReadOnlyList<ClientApplication>> AvailableAsync(
        TenantApplicationAccess access,
        bool includeGrace,
        CancellationToken ct
    )
    {
        var enforce = await modes.GetAsync(ct) == ApplicationAccessMode.Enforce;
        var now = DateTime.UtcNow;
        var available = new List<ClientApplication>();
        foreach (var application in ClientApplicationCodes.Sold)
        {
            var state = access.Resolve(application, now).State;
            var open =
                state == ApplicationAccessState.Allowed
                || (includeGrace && state == ApplicationAccessState.Grace)
                || (!enforce && Array.IndexOf(ClientApplicationCodes.ClientApplications, application) >= 0);
            if (open)
                available.Add(application);
        }
        return available;
    }

    /// <summary>Invitar exige portal o app (APP-018). El error, o null si se puede invitar.</summary>
    public async Task<Error?> CheckClientApplicationsAsync(Guid tenantId, Guid? requestedBy, CancellationToken ct)
    {
        var access = await AccessForAsync(tenantId, ct);
        var now = DateTime.UtcNow;
        var any = Array.Exists(
            ClientApplicationCodes.ClientApplications,
            application => access.Resolve(application, now).State == ApplicationAccessState.Allowed
        );
        if (any)
            return null;

        var mode = await modes.GetAsync(ct);
        if (mode == ApplicationAccessMode.Enforce)
            return ApplicationAccessErrors.ClientApplicationsNotIncluded;
        if (mode == ApplicationAccessMode.Measure)
            await RecordWouldDenyAsync(tenantId, requestedBy, "client_portal,client_mobile", "portal_invitation", ct);
        return null;
    }

    /// <summary>Rastro del corte de una aplicación o de lo que se habría cortado.</summary>
    public Task RecordAsync(Guid tenantId, Guid? userId, string action, string detailsJson, CancellationToken ct) =>
        audit.RecordAsync(tenantId, userId, action, true, ct, detailsJson: detailsJson);

    // El portal en modo identidad solo deja pasar el token restringido (alta de MFA o cambio obligatorio).
    private async Task<Error?> DenialAsync(
        ApplicationAccessDecision decision,
        User user,
        SessionSurface surface,
        CancellationToken ct
    ) =>
        decision.Verdict switch
        {
            ApplicationAccessVerdict.NotIncluded => ApplicationAccessErrors.NotIncluded(decision),
            ApplicationAccessVerdict.IdentityOnly => await IsRestrictedAsync(user, surface, ct)
                ? null
                : ApplicationAccessErrors.NotIncluded(decision),
            _ => null,
        };

    /// <summary>Regla del aviso del operador (DV2-22), para quien arma las marcas con sus propias dependencias.</summary>
    public IOperatorAttestationRequirement Attestation => attestation;

    /// <summary>Marcas del token restringido con las dependencias de esta puerta (contraseña, MFA y aviso).</summary>
    public Task<(bool PasswordChangeOnly, bool MfaEnrollmentOnly, bool AttestationOnly)> RestrictedMarksAsync(
        User user,
        SessionSurface surface,
        CancellationToken ct
    ) => RestrictedTokenMarks.ResolveAsync(user, surface, mfa, mfaOptions.Value.Enforced, attestation, ct);

    private async Task<bool> IsRestrictedAsync(User user, SessionSurface surface, CancellationToken ct)
    {
        var (passwordChangeOnly, mfaEnrollmentOnly, attestationOnly) = await RestrictedMarksAsync(user, surface, ct);
        return passwordChangeOnly || mfaEnrollmentOnly || attestationOnly;
    }

    private Task RecordWouldDenyAsync(
        Guid tenantId,
        Guid? userId,
        string application,
        string point,
        CancellationToken ct
    ) =>
        audit.RecordAsync(
            tenantId,
            userId,
            AuthAuditAction.ApplicationAccessWouldDeny,
            false,
            ct,
            detailsJson: $$"""{"application":"{{application}}","point":"{{point}}"}"""
        );
}
