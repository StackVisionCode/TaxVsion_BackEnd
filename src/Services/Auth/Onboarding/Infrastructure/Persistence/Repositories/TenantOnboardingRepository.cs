using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Infrastructure.Persistence.Repositories;

public sealed class TenantOnboardingRepository(AuthDbContext db) : ITenantOnboardingRepository
{
    // Include(CodeReservations): ahora es entidad normal (no owned) → EF no la auto-incluye. Sin esto,
    // el checkout no detectaría reservas ya aplicadas y el FINALIZE vería "0 code(s)" (no commitea ni
    // arma las líneas de ajuste de la factura).
    public Task<TenantOnboarding?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        db
            .TenantOnboardings.Include(onboarding => onboarding.CodeReservations)
            .FirstOrDefaultAsync(onboarding => onboarding.Id == id, ct);

    public async Task<TenantOnboarding?> ReloadAsync(Guid id, CancellationToken ct = default)
    {
        // Suelta la copia vieja (y sus reservas) para que el próximo guardado no vuelva a chocar.
        foreach (var entry in db.ChangeTracker.Entries<TenantOnboarding>().Where(e => e.Entity.Id == id).ToList())
        {
            foreach (var reservation in entry.Entity.CodeReservations)
                db.Entry(reservation).State = EntityState.Detached;
            entry.State = EntityState.Detached;
        }

        return await GetByIdAsync(id, ct);
    }

    public Task<TenantOnboarding?> GetByRegistrationTokenHashAsync(
        string registrationTokenHash,
        CancellationToken ct = default
    ) =>
        db.TenantOnboardings.FirstOrDefaultAsync(
            onboarding => onboarding.RegistrationTokenHash == registrationTokenHash,
            ct
        );

    public Task<TenantOnboarding?> GetByReceiptFileIdAsync(Guid receiptFileId, CancellationToken ct = default) =>
        db.TenantOnboardings.FirstOrDefaultAsync(onboarding => onboarding.ReceiptFileId == receiptFileId, ct);

    public async Task AddAsync(TenantOnboarding onboarding, CancellationToken ct = default) =>
        await db.TenantOnboardings.AddAsync(onboarding, ct);

    public async Task<IReadOnlyList<TenantOnboarding>> GetDueForRetryAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        // NextRetryAtUtc == null cubre un fallo Transient recién registrado, todavía sin su próximo
        // reintento programado — OnboardingRetryScheduler lo agenda en ese mismo tick.
        await db
            .TenantOnboardings.Where(onboarding =>
                onboarding.Status == TenantOnboardingStatus.ProvisioningFailed
                && (onboarding.NextRetryAtUtc == null || onboarding.NextRetryAtUtc <= nowUtc)
            )
            .OrderBy(onboarding => onboarding.NextRetryAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantOnboarding>> GetStalledProvisioningAsync(
        DateTime startedBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .TenantOnboardings.Where(onboarding =>
                onboarding.Status == TenantOnboardingStatus.Provisioning
                && onboarding.ProvisioningStartedAtUtc <= startedBeforeUtc
            )
            .OrderBy(onboarding => onboarding.ProvisioningStartedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantOnboarding>> GetRegistrationRemindersDueAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .TenantOnboardings.Where(onboarding =>
                onboarding.Status == TenantOnboardingStatus.RegistrationPending
                && onboarding.RegistrationEmailSentAtUtc == null
                && onboarding.PaymentCompletedAtUtc != null
                && onboarding.PaymentCompletedAtUtc <= cutoffUtc
            )
            .OrderBy(onboarding => onboarding.PaymentCompletedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    // OBF-2.7 — huérfanos: pagados que nunca completaron el office-setup, para alerta/metrica.
    // IgnoreQueryFilters por si el aggregate se vuelve tenant-filtered (mismo motivo que GetExpiredPending).
    public async Task<IReadOnlyList<TenantOnboarding>> GetOrphansAsync(
        DateTime paidBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .TenantOnboardings.IgnoreQueryFilters()
            .Where(onboarding =>
                onboarding.PaymentCompletedAtUtc != null
                && onboarding.PaymentCompletedAtUtc < paidBeforeUtc
                && onboarding.RegistrationCompletedAtUtc == null
                && onboarding.TenantId == null
            )
            .OrderBy(onboarding => onboarding.PaymentCompletedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantOnboarding>> GetExpiredPendingAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        // Sweeper fuera de scope HTTP: IgnoreQueryFilters por si el aggregate se vuelve tenant-filtered.
        // Un onboarding con PaymentCompletedAtUtc != null NUNCA se expira — hay dinero cobrado, el usuario
        // tiene derecho a completar el office setup; su recuperación va por el admin recovery flow.
        await db
            .TenantOnboardings.IgnoreQueryFilters()
            .Where(onboarding =>
                (
                    onboarding.Status == TenantOnboardingStatus.PendingPayment
                    || onboarding.Status == TenantOnboardingStatus.PaymentProcessing
                    || onboarding.Status == TenantOnboardingStatus.RegistrationPending
                )
                && onboarding.PaymentCompletedAtUtc == null
                // La edad cuenta desde el último checkout reabierto, no desde la creación.
                && (onboarding.CheckoutStartedAtUtc ?? onboarding.CreatedAtUtc) < createdBeforeUtc
            )
            .OrderBy(onboarding => onboarding.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<(IReadOnlyList<TenantOnboarding> Items, int TotalCount)> SearchAdminAsync(
        SignUpAdminFilter filter,
        CancellationToken ct = default
    )
    {
        var query = db.TenantOnboardings.AsNoTracking();
        if (filter.Status is { } status)
            query = query.Where(onboarding => onboarding.Status == status);
        if (filter.View is { } view)
            query = query.Where(PaidSignUpFilters.For(view, filter.NowUtc));
        if (filter.Search is { Length: > 0 } search)
            query = query.Where(onboarding =>
                onboarding.Email.Contains(search)
                || (onboarding.OfficeName != null && onboarding.OfficeName.Contains(search))
                || (onboarding.RequestedSubdomain != null && onboarding.RequestedSubdomain.Contains(search))
            );

        var totalCount = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(onboarding => onboarding.CreatedAtUtc)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);

        return (items, totalCount);
    }

    public async Task<PaidSignUpCounts> CountPaidUnfinishedAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        return new PaidSignUpCounts(
            await CountAsync(SignUpAdminView.WaitingForCustomer),
            await CountAsync(SignUpAdminView.LinkExpired),
            await CountAsync(SignUpAdminView.SettingUp),
            await CountAsync(SignUpAdminView.NeedsReview)
        );

        Task<int> CountAsync(SignUpAdminView view) =>
            db.TenantOnboardings.CountAsync(PaidSignUpFilters.For(view, nowUtc), ct);
    }

    public async Task<IReadOnlyList<OnboardingPaymentLink>> ListPaymentLinksAsync(
        int skip,
        int take,
        CancellationToken ct = default
    ) =>
        await db
            .TenantOnboardings.AsNoTracking()
            .Where(onboarding => onboarding.PaymentId != null && onboarding.TenantId != null)
            .OrderBy(onboarding => onboarding.Id)
            .Skip(skip)
            .Take(take)
            .Select(onboarding => new OnboardingPaymentLink(
                onboarding.Id,
                onboarding.TenantId!.Value,
                onboarding.ReceiptFileId
            ))
            .ToListAsync(ct);
}
