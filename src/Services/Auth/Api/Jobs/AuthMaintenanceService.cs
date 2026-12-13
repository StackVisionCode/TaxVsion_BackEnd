using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Jobs;

/// <summary>
/// Mantenimiento periódico (cada hora): expira invitaciones vencidas, purga
/// tokens/desafíos caducados hace más de 30 días y cierra las sesiones vencidas. Idempotente y seguro con
/// múltiples réplicas (las operaciones son tolerantes a carreras).
/// Migrable a Quartz cuando se estandarice el scheduling en la plataforma.
/// </summary>
public sealed class AuthMaintenanceService(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    IConfiguration configuration,
    ILogger<AuthMaintenanceService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "auth-maintenance";

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan PurgeAge = TimeSpan.FromDays(30);
    private const int SessionPurgeBatchSize = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // El primer tick corre de inmediato (sin esperar el intervalo) — sin esto, un reinicio
        // con RabbitMQ/Wolverine lento podría ganarle la carrera y SaveChangesAsync (que
        // auto-publica domain events por Wolverine) revienta con WolverineHasNotStartedException.
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    RunOnceAsync,
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Auth maintenance run failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var now = DateTime.UtcNow;

        // 1. Invitaciones pendientes vencidas → Expired.
        // RBAC Fase 5 — housekeeping deliberadamente cross-tenant (limpia expirados/caducados de
        // TODOS los tenants en cada tick); IgnoreQueryFilters() explícito en las 7 queries.
        var expiredInvitations = await db
            .Invitations.IgnoreQueryFilters()
            .Where(invitation => invitation.Status == InvitationStatus.Pending && invitation.ExpiresAtUtc <= now)
            .ToListAsync(ct);
        foreach (var invitation in expiredInvitations)
            invitation.MarkExpired(now);

        // 2. Purga de artefactos caducados hace más de PurgeAge.
        var cutoff = now.Subtract(PurgeAge);

        var oldRefreshTokens = await db
            .RefreshTokens.IgnoreQueryFilters()
            .Where(token => token.ExpiresAtUtc < cutoff)
            .ToListAsync(ct);
        db.RefreshTokens.RemoveRange(oldRefreshTokens);

        var oldChallenges = await db
            .MfaChallenges.IgnoreQueryFilters()
            .Where(challenge => challenge.ExpiresAtUtc < cutoff)
            .ToListAsync(ct);
        db.MfaChallenges.RemoveRange(oldChallenges);

        var oldResetTokens = await db
            .PasswordResetTokens.IgnoreQueryFilters()
            .Where(token => token.ExpiresAtUtc < cutoff)
            .ToListAsync(ct);
        db.PasswordResetTokens.RemoveRange(oldResetTokens);

        var oldEmailTokens = await db
            .EmailVerificationTokens.IgnoreQueryFilters()
            .Where(token => token.ExpiresAtUtc < cutoff)
            .ToListAsync(ct);
        db.EmailVerificationTokens.RemoveRange(oldEmailTokens);

        var oldPhoneTokens = await db
            .PhoneVerificationTokens.IgnoreQueryFilters()
            .Where(token => token.ExpiresAtUtc < cutoff)
            .ToListAsync(ct);
        db.PhoneVerificationTokens.RemoveRange(oldPhoneTokens);

        var oldDevices = await db
            .TrustedDevices.IgnoreQueryFilters()
            .Where(device => device.ExpiresAtUtc < cutoff)
            .ToListAsync(ct);
        db.TrustedDevices.RemoveRange(oldDevices);

        var stalePendingAvatars = await DiscardStalePendingAvatarsAsync(db, now, ct);
        await PurgeExpiredEmailChallengesAsync(db, cutoff, ct);

        var changes = await db.SaveChangesAsync(ct);
        if (changes > 0)
        {
            logger.LogInformation(
                "Auth maintenance: {ExpiredInvitations} invitations expired, {StaleAvatars} stale pending avatars discarded, {Changes} rows affected.",
                expiredInvitations.Count,
                stalePendingAvatars,
                changes
            );
        }

        await SweepExpiredSessionsAsync(now, ct);
        await SweepExpiredApplicationGraceAsync(now, ct);
        await PurgeOldSessionsAsync(now, ct);
        await SweepExpiredOwnershipTransfersAsync(now, ct);
    }

    /// <summary>
    /// D-32: transferencias de dueño que nadie aceptó en el plazo quedan vencidas. Una por unidad, con su auditoría.
    /// </summary>
    private async Task SweepExpiredOwnershipTransfersAsync(DateTime now, CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            due = await scope
                .ServiceProvider.GetRequiredService<IOwnershipRepository>()
                .GetDueTransferIdsAsync(now, OwnershipTransferSweep.BatchSize, ct);
        }
        if (due.Count == 0)
            return;

        var correlationId = Guid.NewGuid().ToString("N");
        var summary = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            due,
            (transferId, unit, token) =>
                OwnershipTransferSweep.ExpireAsync(
                    transferId,
                    now,
                    unit.Services.GetRequiredService<IOwnershipRepository>(),
                    unit.Services.GetRequiredService<IAuthAuditWriter>(),
                    unit.Services.GetRequiredService<BuildingBlocks.Persistence.IUnitOfWork>(),
                    correlationId,
                    token
                ),
            logger,
            ct
        );
        if (summary.Committed > 0)
            logger.LogInformation("Auth maintenance: {Expired} ownership transfers expired.", summary.Committed);
    }

    /// <summary>
    /// Inv. 05 (APP-014): oficinas con la gracia de la app del cliente vencida → se cierran sus sesiones móviles de
    /// clientes y se avisa SessionEnded. Una oficina por unidad, en lotes; solo en <c>Enforce</c>.
    /// </summary>
    private async Task SweepExpiredApplicationGraceAsync(DateTime now, CancellationToken ct)
    {
        var lostBefore = now.AddDays(-TenantApplicationAccess.ClientMobileGraceDays);
        IReadOnlyList<Guid> tenants;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var mode = await scope.ServiceProvider.GetRequiredService<IApplicationAccessModeReader>().GetAsync(ct);
            if (mode != ApplicationAccessMode.Enforce)
                return;
            tenants = await scope
                .ServiceProvider.GetRequiredService<IApplicationAccessQueries>()
                .FindTenantsWithExpiredMobileGraceAsync(lostBefore, ApplicationGraceExpirySweep.BatchSize, ct);
        }
        if (tenants.Count == 0)
            return;

        var summary = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            tenants,
            (tenantId, unit, token) =>
                ApplicationGraceExpirySweep.CloseAsync(
                    tenantId,
                    unit.Services.GetRequiredService<ITenantPlanLimitsStore>(),
                    unit.Services.GetRequiredService<IApplicationAccessQueries>(),
                    unit.Services.GetRequiredService<SessionAccessCutoff>(),
                    unit.Outbox,
                    now,
                    token
                ),
            logger,
            ct
        );
        if (summary.Committed > 0)
            logger.LogInformation(
                "Auth maintenance: client app sessions closed in {Tenants} offices after the grace.",
                summary.Committed
            );
    }

    /// <summary>
    /// Borra las sesiones cerradas hace más de <c>Auth:Sessions:RetentionMonths</c> (12 por defecto; 0 no
    /// borra nada). Por lotes cortos para no bloquear la tabla. Las abiertas y la auditoría no se tocan.
    /// </summary>
    private async Task PurgeOldSessionsAsync(DateTime now, CancellationToken ct)
    {
        var months = configuration.GetValue("Auth:Sessions:RetentionMonths", 12);
        if (months <= 0)
            return;

        var closedBefore = now.AddMonths(-months);
        var purged = 0;
        while (true)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var removed = await scope
                .ServiceProvider.GetRequiredService<ISessionHistory>()
                .PurgeClosedBeforeAsync(closedBefore, SessionPurgeBatchSize, ct);
            purged += removed;
            if (removed < SessionPurgeBatchSize)
                break;
        }

        if (purged > 0)
            logger.LogInformation("Auth maintenance: {Purged} closed sessions past retention removed.", purged);
    }

    /// <summary>
    /// Sesiones vivas sin ningún refresh vigente: se cierran con <c>RevokedReason = "expired"</c> y se avisa
    /// <c>SessionEndedIntegrationEvent</c>. Una sesión por unidad (cierre y aviso juntos), en lotes.
    /// </summary>
    private async Task SweepExpiredSessionsAsync(DateTime now, CancellationToken ct)
    {
        var closed = 0;
        while (true)
        {
            IReadOnlyList<Guid> expired;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                expired = await scope
                    .ServiceProvider.GetRequiredService<IExpiredSessionQuery>()
                    .FindExpiredSessionIdsAsync(now, ExpiredSessionSweep.BatchSize, ct);
            }
            if (expired.Count == 0)
                break;

            var summary = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
                scopeFactory,
                expired,
                (sessionId, unit, token) =>
                    ExpiredSessionSweep.CloseAsync(
                        sessionId,
                        unit.Services.GetRequiredService<ISessionRepository>(),
                        unit.Outbox,
                        now,
                        token
                    ),
                logger,
                ct
            );
            closed += summary.Committed;

            // Lote incompleto o sin avance (todo falló): el resto queda para el próximo tick.
            if (expired.Count < ExpiredSessionSweep.BatchSize || summary.Committed == 0)
                break;
        }

        if (closed > 0)
            logger.LogInformation("Auth maintenance: {Closed} expired sessions closed.", closed);
    }

    // F2-03 (CP-14, D-41): desafíos de correo del alta vencidos antes del corte (30 días); guardan el correo.
    public static async Task<int> PurgeExpiredEmailChallengesAsync(
        AuthDbContext db,
        DateTime cutoff,
        CancellationToken ct
    )
    {
        var old = await db
            .EmailVerificationChallenges.IgnoreQueryFilters()
            .Where(challenge => challenge.ExpiresAtUtc < cutoff)
            .ToListAsync(ct);
        db.EmailVerificationChallenges.RemoveRange(old);
        return old.Count;
    }

    /// <summary>
    /// Fotos de perfil que siguen pendientes pasado <see cref="User.AvatarPendingTimeout"/>: el antivirus
    /// nunca respondió. /auth/me ya las reporta como no pendientes; esto solo limpia la fila. Si el
    /// archivo aparece después, el consumer lo ve huérfano y pide borrarlo.
    /// </summary>
    public static async Task<int> DiscardStalePendingAvatarsAsync(AuthDbContext db, DateTime now, CancellationToken ct)
    {
        var staleBefore = now - User.AvatarPendingTimeout;
        var users = await db
            .Users.IgnoreQueryFilters()
            .Where(user =>
                user.PendingAvatarRequestedAtUtc != null
                && user.PendingAvatarRequestedAtUtc < staleBefore
                // En revisión de contenido espera al revisor: no es un antivirus que no respondió.
                && !(
                    user.AvatarModerationState == AvatarModerationState.UnderReview
                    && user.AvatarModerationFileId == user.PendingAvatarFileId
                )
            )
            .ToListAsync(ct);

        foreach (var user in users)
            user.DiscardPendingAvatar(user.PendingAvatarFileId!.Value);

        return users.Count;
    }
}
