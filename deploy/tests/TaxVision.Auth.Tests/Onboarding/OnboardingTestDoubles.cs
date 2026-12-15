using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Sessions;
using TaxVision.Auth.Onboarding.Domain.EmailVerification;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Tests.Onboarding;

internal sealed class FakeAuthAuditWriter : IAuthAuditWriter
{
    public AuthAuditLog? Written { get; private set; }

    public Task AddAsync(AuthAuditLog log, CancellationToken ct = default)
    {
        Written = log;
        return Task.CompletedTask;
    }
}

internal sealed class FakeRequestContext : IRequestContext
{
    public string? IpAddress => "203.0.113.10";
    public string? UserAgent => "test-agent";
    public string? ActorType => null;
}

/// <summary>Test doubles for PayFlow's Onboarding module, shared across the Fase 9 handler/consumer tests.</summary>
internal sealed class FakeOnboardingMetrics : IOnboardingMetrics
{
    public void RecordStarted() { }

    public void RecordCompleted() { }

    public void RecordFailed(string step) { }

    public void RecordManualReview() { }

    public void RecordDurationSeconds(double seconds, string outcome) { }

    public void RecordHttpClientRetry(string clientName) { }

    public void RecordHttpClientCircuitOpened(string clientName) { }
}

/// <summary>Fake best-effort catalog lookup. Devuelve el nombre configurado (o null si no) sin
/// pegarle a Subscription — el fix en vivo del día agregó <see cref="IPlanCatalogClient"/> como
/// dep de <c>PreviewRegistrationHandler</c> y <c>OnboardingPaymentSucceededConsumer</c>.</summary>
internal sealed class FakePlanCatalogClient(string? planName = null) : IPlanCatalogClient
{
    public Task<string?> GetPlanNameAsync(Guid planId, CancellationToken ct = default) => Task.FromResult(planName);
}

internal sealed class FakeEmailVerificationChallengeRepository : IEmailVerificationChallengeRepository
{
    public EmailVerificationChallenge? Challenge { get; set; }
    public List<EmailVerificationChallenge> Store { get; } = new();
    public List<EmailVerificationChallenge> Added { get; } = new();

    public Task<EmailVerificationChallenge?> GetByIdAsync(Guid challengeId, CancellationToken ct = default)
    {
        if (Challenge is not null && Challenge.Id == challengeId)
            return Task.FromResult<EmailVerificationChallenge?>(Challenge);
        return Task.FromResult(Store.FirstOrDefault(c => c.Id == challengeId));
    }

    public Task<IReadOnlyCollection<EmailVerificationChallenge>> ListActiveByEmailAsync(
        string email,
        DateTime nowUtc,
        CancellationToken ct = default
    )
    {
        var normalized = email?.Trim().ToLowerInvariant() ?? string.Empty;
        IReadOnlyCollection<EmailVerificationChallenge> result = Store
            .Where(c =>
                c.Email == normalized && c.SupersededAtUtc == null && c.VerifiedAtUtc == null && c.ExpiresAtUtc > nowUtc
            )
            .ToList();
        return Task.FromResult(result);
    }

    public Task AddAsync(EmailVerificationChallenge challenge, CancellationToken ct = default)
    {
        Added.Add(challenge);
        Store.Add(challenge);
        return Task.CompletedTask;
    }
}

/// <summary>El primer guardado choca como si otro proceso hubiera guardado la misma fila antes.</summary>
internal sealed class ConflictOnFirstSaveUnitOfWork : BuildingBlocks.Persistence.IUnitOfWork
{
    private int _saves;

    public Task<int> SaveChangesAsync(CancellationToken ct = default) =>
        ++_saves == 1
            ? throw new ConflictException("Concurrency.Conflict", "The record was updated by another process.")
            : Task.FromResult(1);
}

internal sealed class FakeTenantOnboardingRepository : ITenantOnboardingRepository
{
    public TenantOnboarding? Existing { get; set; }
    public IReadOnlyList<OnboardingPaymentLink> PaymentLinks { get; set; } = [];

    public Task<IReadOnlyList<OnboardingPaymentLink>> ListPaymentLinksAsync(
        int skip,
        int take,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<OnboardingPaymentLink>>([.. PaymentLinks.Skip(skip).Take(take)]);

    public TenantOnboarding? Added { get; private set; }

    public Task<TenantOnboarding?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Existing);

    public Task<TenantOnboarding?> GetByRegistrationTokenHashAsync(
        string registrationTokenHash,
        CancellationToken ct = default
    ) => Task.FromResult(Existing?.RegistrationTokenHash == registrationTokenHash ? Existing : null);

    public Task<TenantOnboarding?> GetByReceiptFileIdAsync(Guid receiptFileId, CancellationToken ct = default) =>
        Task.FromResult(Existing?.ReceiptFileId == receiptFileId ? Existing : null);

    public Task AddAsync(TenantOnboarding onboarding, CancellationToken ct = default)
    {
        Added = onboarding;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TenantOnboarding>> GetDueForRetryAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<TenantOnboarding>>(Existing is null ? [] : [Existing]);

    public IReadOnlyList<TenantOnboarding> StalledProvisioning { get; set; } = [];
    public DateTime? LastStalledCutoffUtc { get; private set; }

    public Task<IReadOnlyList<TenantOnboarding>> GetStalledProvisioningAsync(
        DateTime startedBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    )
    {
        LastStalledCutoffUtc = startedBeforeUtc;
        return Task.FromResult(StalledProvisioning);
    }

    public IReadOnlyList<TenantOnboarding> RemindersDue { get; set; } = [];

    public Task<IReadOnlyList<TenantOnboarding>> GetRegistrationRemindersDueAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    ) => Task.FromResult(RemindersDue);

    public IReadOnlyList<TenantOnboarding> ExpiredPending { get; set; } = [];
    public DateTime? LastExpiredPendingCutoffUtc { get; private set; }

    public Task<IReadOnlyList<TenantOnboarding>> GetExpiredPendingAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    )
    {
        LastExpiredPendingCutoffUtc = createdBeforeUtc;
        return Task.FromResult(ExpiredPending);
    }

    /// <summary>Estado que deja en la base otro proceso; ReloadAsync lo devuelve en lugar de la copia vieja.</summary>
    public TenantOnboarding? Reloaded { get; set; }

    public Task<TenantOnboarding?> ReloadAsync(Guid id, CancellationToken ct = default)
    {
        if (Reloaded is not null)
            Existing = Reloaded;
        return Task.FromResult(Existing);
    }

    public IReadOnlyList<TenantOnboarding> Orphans { get; set; } = [];
    public DateTime? LastOrphanCutoffUtc { get; private set; }

    public Task<IReadOnlyList<TenantOnboarding>> GetOrphansAsync(
        DateTime paidBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    )
    {
        LastOrphanCutoffUtc = paidBeforeUtc;
        return Task.FromResult(Orphans);
    }

    public Task<PaidSignUpCounts> CountPaidUnfinishedAsync(DateTime nowUtc, CancellationToken ct = default) =>
        Task.FromResult(new PaidSignUpCounts(0, 0, 0, 0));

    public Task<(IReadOnlyList<TenantOnboarding> Items, int TotalCount)> SearchAdminAsync(
        SignUpAdminFilter filter,
        CancellationToken ct = default
    )
    {
        IReadOnlyList<TenantOnboarding> items = Existing is null ? [] : [Existing];
        return Task.FromResult((items, items.Count));
    }
}

internal sealed class FakeOnboardingReturnReferenceStore : IOnboardingReturnReferenceStore
{
    public Guid? IssuedFor { get; private set; }
    public Guid? Resolves { get; set; }
    public string Issued { get; } = "return-ref-" + Guid.NewGuid().ToString("N");

    public Task<string> IssueAsync(Guid onboardingId, TimeSpan ttl, CancellationToken ct = default)
    {
        IssuedFor = onboardingId;
        return Task.FromResult(Issued);
    }

    public Task<Guid?> ResolveAsync(string reference, CancellationToken ct = default) => Task.FromResult(Resolves);
}

internal sealed class FakeOnboardingSessionStore : IOnboardingSessionStore
{
    public Dictionary<string, OnboardingSession> Sessions { get; } = [];
    public List<string> RemovedHashes { get; } = [];

    public Task SetAsync(
        string sessionTokenHash,
        OnboardingSession session,
        TimeSpan ttl,
        CancellationToken ct = default
    )
    {
        Sessions[sessionTokenHash] = session;
        return Task.CompletedTask;
    }

    public Task<OnboardingSession?> GetAsync(string sessionTokenHash, CancellationToken ct = default) =>
        Task.FromResult(Sessions.TryGetValue(sessionTokenHash, out var session) ? session : null);

    public Task RemoveAsync(string sessionTokenHash, CancellationToken ct = default)
    {
        RemovedHashes.Add(sessionTokenHash);
        Sessions.Remove(sessionTokenHash);
        return Task.CompletedTask;
    }
}

internal sealed class FakePaymentAppOnboardingClient(Result<PaymentAppCheckoutResult> result)
    : IPaymentAppOnboardingClient
{
    public PaymentAppCheckoutRequest? LastRequest { get; private set; }
    public PaymentAppPaymentOptionsRequest? LastOptionsRequest { get; private set; }
    public PaymentAppReconcileRequest? LastReconcileRequest { get; private set; }
    public Result<PaymentAppPaymentOptionsResult> OptionsResult { get; set; } =
        Result.Success(
            new PaymentAppPaymentOptionsResult([
                new PaymentAppPaymentOption(
                    "Stripe",
                    "Card",
                    "Card",
                    Enabled: true,
                    Priority: 10,
                    DisabledReason: null
                ),
            ])
        );
    public Result<PaymentAppReconcileResult> ReconcileResult { get; set; } =
        Result.Success(
            new PaymentAppReconcileResult(
                Guid.NewGuid(),
                OnboardingPaymentStatus.Processing,
                4900,
                "USD",
                FailureCode: null,
                FailureMessage: null,
                ProviderPaymentReference: null,
                PaidAtUtc: null
            )
        );

    public Task<Result<PaymentAppCheckoutResult>> CreateCheckoutAsync(
        PaymentAppCheckoutRequest request,
        CancellationToken ct = default
    )
    {
        LastRequest = request;
        return Task.FromResult(result);
    }

    public Task<Result<PaymentAppPaymentOptionsResult>> GetPaymentOptionsAsync(
        PaymentAppPaymentOptionsRequest request,
        CancellationToken ct = default
    )
    {
        LastOptionsRequest = request;
        return Task.FromResult(OptionsResult);
    }

    public Task<Result<PaymentAppReconcileResult>> ReconcileCheckoutAsync(
        PaymentAppReconcileRequest request,
        CancellationToken ct = default
    )
    {
        LastReconcileRequest = request;
        return Task.FromResult(ReconcileResult);
    }
}

internal sealed class FakeReceiptDocumentClient(Result result) : IReceiptDocumentClient
{
    public RequestReceiptGenerationRequest? LastRequest { get; private set; }

    public Task<Result> RequestReceiptGenerationAsync(
        RequestReceiptGenerationRequest request,
        CancellationToken ct = default
    )
    {
        LastRequest = request;
        return Task.FromResult(result);
    }
}

internal sealed class FakeCloudStorageDownloadUrlClient(Result<Uri> result) : ICloudStorageDownloadUrlClient
{
    public Guid? LastFileId { get; private set; }

    public Task<Result<Uri>> GetDownloadUrlAsync(Guid fileId, CancellationToken ct = default)
    {
        LastFileId = fileId;
        return Task.FromResult(result);
    }
}

internal sealed class FakeTenantProvisioningClient(Result result) : ITenantProvisioningClient
{
    public CreateTenantForOnboardingRequest? LastRequest { get; private set; }

    public Task<Result> CreateTenantAsync(CreateTenantForOnboardingRequest request, CancellationToken ct = default)
    {
        LastRequest = request;
        return Task.FromResult(result);
    }
}

internal sealed class FakeSubscriptionActivationClient(Result result) : ISubscriptionActivationClient
{
    public ActivateSubscriptionForOnboardingRequest? LastRequest { get; private set; }

    public Task<Result> ActivateAsync(ActivateSubscriptionForOnboardingRequest request, CancellationToken ct = default)
    {
        LastRequest = request;
        return Task.FromResult(result);
    }
}

internal sealed class FakeTokenReferenceStore : ITokenReferenceStore
{
    public string? Stored { get; private set; }
    public Guid Reference { get; } = Guid.NewGuid();
    public Guid? StoredReference { get; private set; }
    public string? ToConsume { get; set; }
    public string? ToPeek { get; set; }

    public Task<Guid> StoreAsync(string rawToken, CancellationToken ct = default)
    {
        Stored = rawToken;
        StoredReference = Reference;
        return Task.FromResult(Reference);
    }

    public Task StoreAsync(Guid reference, string rawToken, CancellationToken ct = default)
    {
        Stored = rawToken;
        StoredReference = reference;
        return Task.CompletedTask;
    }

    public Task StoreAsync(Guid reference, string rawToken, TimeSpan ttl, CancellationToken ct = default)
    {
        Stored = rawToken;
        StoredReference = reference;
        StoredTtl = ttl;
        return Task.CompletedTask;
    }

    public TimeSpan? StoredTtl { get; private set; }

    public Task<string?> ConsumeAsync(Guid reference, CancellationToken ct = default) =>
        Task.FromResult(reference == Reference || reference == StoredReference ? ToConsume : null);

    public Task<string?> PeekAsync(Guid reference, CancellationToken ct = default) =>
        Task.FromResult(reference == Reference || reference == StoredReference ? ToPeek : null);
}

internal static class OnboardingTestFactory
{
    public static EmailVerificationChallenge VerifiedChallenge(string email, DateTime nowUtc)
    {
        var challenge = EmailVerificationChallenge.Create(email, "123456", nowUtc, TimeSpan.FromMinutes(10)).Value;
        if (!challenge.Verify("123456", nowUtc).IsSuccess)
            throw new InvalidOperationException("Test setup failure: could not verify the OTP challenge.");
        return challenge;
    }

    public static TenantOnboarding NewOnboarding(DateTime now) =>
        TenantOnboarding.Create("buyer@example.com", now, Guid.NewGuid(), "Ada", "Lovelace", null, now).Value;
}
