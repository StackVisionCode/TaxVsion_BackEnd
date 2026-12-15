using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Onboarding.Application;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Admin.Commands;
using TaxVision.Auth.Onboarding.Application.Admin.Queries;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Onboarding.Domain.ValueObjects;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Onboarding.Admin;

/// <summary>
/// V2-F2-L04: cada acción de OnboardingAdminController queda en la auditoría de operadores, sin el correo ni el
/// nombre del comprador. El detalle cuenta como lectura sensible.
/// </summary>
public sealed class OnboardingAdminOperatorAuditTests
{
    private const string Reason = "Customer asked for help by phone";
    private static readonly DateTime Now = DateTime.UtcNow;
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Resume_records_operator_audit()
    {
        var onboarding = FailedAt(TenantProvisioningStep.Tenant);

        var result = await ResumeOnboardingAdminHandler.Handle(
            new ResumeOnboardingAdminCommand(onboarding.Id, AuthOperatorStamps.Operator),
            Repo(onboarding),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        AssertAudit(AuthOperatorAudit.OnboardingResumed, onboarding);
    }

    [Fact]
    public async Task Update_and_resume_records_operator_audit()
    {
        var onboarding = FailedAt(TenantProvisioningStep.Tenant);

        var result = await UpdateAndResumeOnboardingAdminHandler.Handle(
            new UpdateAndResumeOnboardingAdminCommand(onboarding.Id, "castillo-tax", null, AuthOperatorStamps.Operator),
            Repo(onboarding),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AssertAudit(AuthOperatorAudit.OnboardingUpdatedAndResumed, onboarding);
        Assert.Contains("castillo-tax", audit.AfterJson);
    }

    [Fact]
    public async Task Force_complete_records_operator_audit()
    {
        var onboarding = FailedAt(TenantProvisioningStep.CloudStorage);

        var result = await ForceCompleteOnboardingAdminHandler.Handle(
            new ForceCompleteOnboardingAdminCommand(onboarding.Id, Reason, AuthOperatorStamps.Operator),
            Repo(onboarding),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AssertAudit(AuthOperatorAudit.OnboardingForceCompleted, onboarding);
        Assert.Equal(Reason, audit.Reason);
        Assert.Contains("Completed", audit.AfterJson);
    }

    [Fact]
    public async Task Cancel_and_refund_records_operator_audit()
    {
        var onboarding = FailedAt(TenantProvisioningStep.CloudStorage);

        var result = await CancelAndRefundOnboardingAdminHandler.Handle(
            new CancelAndRefundOnboardingAdminCommand(
                onboarding.Id,
                Reason,
                "I understand this is irreversible",
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            Repo(onboarding),
            new FakeUnitOfWork(),
            _bus,
            new FakeCorrelationContext(),
            new FakeOnboardingMetrics(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AssertAudit(AuthOperatorAudit.OnboardingCancelledAndRefunded, onboarding);
        Assert.Contains("Refunded", audit.AfterJson);
    }

    [Fact]
    public async Task Resend_receipt_records_operator_audit()
    {
        var onboarding = Paid();

        var result = await ResendOnboardingReceiptAdminHandler.Handle(
            new ResendOnboardingReceiptAdminCommand(onboarding.Id, AuthOperatorStamps.Operator),
            Repo(onboarding),
            new FakePlanCatalogClient("Enterprise"),
            _bus,
            FixedPlatformSettings.For("taxoffix.test"),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        AssertAudit(AuthOperatorAudit.OnboardingReceiptResent, onboarding);
    }

    [Fact]
    public async Task Replay_payment_links_records_one_audit_with_the_count()
    {
        var repository = new FakeTenantOnboardingRepository
        {
            PaymentLinks = [new OnboardingPaymentLink(Guid.NewGuid(), Guid.NewGuid(), null)],
        };

        var result = await ReplayOnboardingPaymentLinksAdminHandler.Handle(
            new ReplayOnboardingPaymentLinksAdminCommand(AuthOperatorStamps.Operator),
            repository,
            _bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(AuthOperatorAudit.OnboardingPaymentLinksReplayed, audit.Action);
        Assert.Contains("\"replayed\":1", audit.AfterJson);
        Assert.Equal(PlatformTenant.Id.ToString(), _bus.TenantId);
    }

    [Fact]
    public async Task Resend_registration_email_records_operator_audit()
    {
        var onboarding = Paid();

        var result = await ResendOnboardingRegistrationEmailAdminHandler.Handle(
            new ResendOnboardingRegistrationEmailAdminCommand(
                onboarding.Id,
                Reason,
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            Repo(onboarding),
            new HashingTokens(),
            new FakeTokenReferenceStore(),
            new FakePlanCatalogClient("Enterprise"),
            new FakeUnitOfWork(),
            _bus,
            new FakeCorrelationContext(),
            Options.Create(new OnboardingOptions()),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        AssertAudit(AuthOperatorAudit.OnboardingRegistrationEmailResent, onboarding);
    }

    [Fact]
    public async Task Reactivate_records_operator_audit()
    {
        var onboarding = Paid();
        Assert.True(onboarding.MarkExpired().IsSuccess);

        var result = await ReactivateExpiredOnboardingAdminHandler.Handle(
            new ReactivateExpiredOnboardingAdminCommand(
                onboarding.Id,
                Reason,
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            Repo(onboarding),
            new HashingTokens(),
            new FakeTokenReferenceStore(),
            new FakePlanCatalogClient("Enterprise"),
            new FakeUnitOfWork(),
            _bus,
            new FakeCorrelationContext(),
            Options.Create(new OnboardingOptions()),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AssertAudit(AuthOperatorAudit.OnboardingReactivated, onboarding);
        Assert.Contains("Expired", audit.BeforeJson);
    }

    [Fact]
    public async Task Detail_is_a_sensitive_read()
    {
        var onboarding = Paid();
        var unitOfWork = new FakeUnitOfWork();

        var result = await GetOnboardingAdminDetailHandler.Handle(
            new GetOnboardingAdminDetailQuery(onboarding.Id, AuthOperatorStamps.Operator),
            Repo(onboarding),
            new FakePlanCatalogClient("Pro"),
            unitOfWork,
            _bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AssertAudit(AuthOperatorAudit.OnboardingViewed, onboarding);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Without_stamp_nothing_is_recorded()
    {
        var onboarding = Paid();

        await GetOnboardingAdminDetailHandler.Handle(
            new GetOnboardingAdminDetailQuery(onboarding.Id),
            Repo(onboarding),
            new FakePlanCatalogClient("Pro"),
            new FakeUnitOfWork(),
            _bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Empty(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    private PlatformOperatorActionRecordedIntegrationEvent AssertAudit(string action, TenantOnboarding onboarding)
    {
        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(action, audit.Action);
        Assert.Equal("TenantOnboarding", audit.ResourceType);
        Assert.Equal(onboarding.Id.ToString(), audit.ResourceId);
        Assert.Equal(onboarding.TenantId, audit.TargetTenantId);
        Assert.Equal(AuthOperatorStamps.OperatorId, audit.OperatorUserId);
        // Nunca datos del comprador.
        Assert.DoesNotContain(onboarding.Email, (audit.BeforeJson ?? "") + (audit.AfterJson ?? ""));
        Assert.DoesNotContain(onboarding.FirstName, (audit.BeforeJson ?? "") + (audit.AfterJson ?? ""));
        return audit;
    }

    private static FakeTenantOnboardingRepository Repo(TenantOnboarding onboarding) => new() { Existing = onboarding };

    private static TenantOnboarding Paid()
    {
        var onboarding = OnboardingTestFactory.NewOnboarding(Now);
        onboarding.MarkPaymentProcessing(Guid.NewGuid(), "cs_test");
        onboarding.MarkPaymentCompleted("cs_test", Now);
        onboarding.SetRegistrationToken(RegistrationTokenHash.Create(new string('a', 64)).Value, Now.AddHours(72));
        return onboarding;
    }

    private static TenantOnboarding FailedAt(TenantProvisioningStep step)
    {
        var onboarding = Paid();
        onboarding.StartProvisioning(
            "Castillo Tax",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "ua",
            Now
        );
        if (step is TenantProvisioningStep.CloudStorage)
        {
            onboarding.SetTenantCreated(Guid.NewGuid());
            onboarding.SetTenantAdminCreated(Guid.NewGuid());
            onboarding.SetSubscriptionActivated(Guid.NewGuid());
        }
        onboarding.MarkProvisioningFailed(step, "Step.RequestFailed", "boom");
        return onboarding;
    }

    private sealed class HashingTokens : ISecureTokenService
    {
        public string GenerateToken(int byteLength = 32) => "raw-token";

        public string GenerateNumericCode(int digits = 6) => "123456";

        public string Hash(string rawToken) => new('c', 64);
    }
}
