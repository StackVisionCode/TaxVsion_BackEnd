using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Admin;
using TaxVision.Signature.Application.Audit;
using TaxVision.Signature.Application.Platform;
using TaxVision.Signature.Application.Quota.Policy;
using TaxVision.Signature.Application.Settings.Commands.ApplyPlanConstraints;
using TaxVision.Signature.Domain.Platform;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Tests.Application.Offboarding;
using TaxVision.Signature.Tests.Delivery;
using TaxVision.Signature.Tests.Quota;

namespace TaxVision.Signature.Tests.Application;

/// <summary>
/// V2-F2-L07: con el sello del operador, las escrituras de configuración y las reparaciones de plataforma publican
/// un registro de auditoría (sin datos de oficinas). Sin sello no se publica nada.
/// </summary>
public sealed class SignatureOperatorAuditTests
{
    private const string Reason = "Repair requested by platform support";
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly PlatformOperatorStamp Operator = new(
        Guid.Parse("8b2e3f40-5c6d-4e7f-9a01-b2c3d4e5f6a8"),
        "203.0.113.7",
        "trace-ops"
    );

    [Fact]
    public async Task Plan_constraints_with_a_stamp_record_one_entry_for_the_tenant()
    {
        var bus = new CapturingBus();

        var result = await ApplyConstraintsAsync(bus, Operator);

        Assert.True(result.IsSuccess);
        var record = SingleAudit(bus);
        Assert.Equal(SignatureOperatorAudit.PlanConstraintsApplied, record.Action);
        Assert.Equal(SignatureOperatorAudit.SettingsResource, record.ResourceType);
        Assert.Equal(Tenant.ToString(), record.ResourceId);
        Assert.Equal(Tenant, record.TargetTenantId);
        Assert.Equal(Operator.OperatorUserId, record.OperatorUserId);
        Assert.Equal("Signature", record.SourceService);
        // DV2-15: solo se puede quitar la excepción; el registro guarda los techos en null.
        Assert.Contains("\"maxSignersPerRequest\":null", record.AfterJson);
        Assert.Contains("\"allowedChannels\":null", record.AfterJson);
        Assert.Contains("\"maxLinkExpirationHours\":null", record.AfterJson);
    }

    [Fact]
    public async Task Plan_constraints_without_a_stamp_record_nothing()
    {
        var bus = new CapturingBus();

        var result = await ApplyConstraintsAsync(bus, stamp: null);

        Assert.True(result.IsSuccess);
        Assert.Empty(bus.Messages.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    [Fact]
    public async Task Platform_settings_record_only_the_fields_that_changed()
    {
        var bus = new CapturingBus();
        var settings = SignaturePlatformSettings.Defaults();

        var result = await SignaturePlatformSettingsHandler.Handle(
            new UpdateSignaturePlatformSettingsCommand(
                6,
                15,
                30,
                5,
                30,
                1_500_000,
                10,
                25,
                20,
                200,
                6,
                12,
                Guid.NewGuid(),
                Operator
            ),
            new PlatformSettingsStore(settings),
            new UncachedPlatformSettings(settings),
            new CountingUnitOfWork(),
            bus,
            NullLogger<SignaturePlatformSettings>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = SingleAudit(bus);
        Assert.Equal(SignatureOperatorAudit.PlatformSettingsUpdated, record.Action);
        Assert.Equal(SignatureOperatorAudit.PlatformSettingsResource, record.ResourceType);
        Assert.Null(record.TargetTenantId);
        Assert.Equal("{\"otpLifetimeMinutes\":10,\"maxRolesPerTemplate\":20}", record.BeforeJson);
        Assert.Equal("{\"otpLifetimeMinutes\":15,\"maxRolesPerTemplate\":25}", record.AfterJson);
    }

    [Fact]
    public async Task Quota_policy_records_the_mode_and_the_reason()
    {
        var bus = new CapturingBus();

        var result = await ChangeSignatureQuotaPolicyHandler.Handle(
            new ChangeSignatureQuotaPolicyCommand(Reason, Guid.NewGuid(), SignatureQuotaMode.Measure, Operator),
            new InMemorySignatureQuotaPolicies(),
            new CountingUnitOfWork(),
            bus,
            new FixedClock(SignatureQuotaHarness.Noon),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = SingleAudit(bus);
        Assert.Equal(SignatureOperatorAudit.QuotaPolicyChanged, record.Action);
        Assert.Equal(SignatureOperatorAudit.QuotaPolicyResource, record.ResourceType);
        Assert.Equal("{\"mode\":\"Measure\"}", record.AfterJson);
        Assert.Equal(Reason, record.Reason);
    }

    [Theory]
    [InlineData(false, "{\"dryRun\":false,\"missingLines\":2,\"linesAdded\":2,\"emptyChains\":1}")]
    [InlineData(true, "{\"dryRun\":true,\"missingLines\":2,\"linesAdded\":0,\"emptyChains\":1}")]
    public async Task A_repair_records_reason_dry_run_and_counts(bool dryRun, string expectedAfter)
    {
        var bus = new CapturingBus();

        var result = await BackfillCompletedAuditLinesHandler.Handle(
            new BackfillCompletedAuditLinesCommand(Tenant, dryRun, Reason, Operator),
            new TwoGapsStore(),
            TimeProvider.System,
            bus,
            NullLogger<BackfillCompletedAuditLinesCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = SingleAudit(bus);
        Assert.Equal(SignatureOperatorAudit.CompletedAuditLinesBackfilled, record.Action);
        Assert.Equal(SignatureOperatorAudit.RepairResource, record.ResourceType);
        Assert.Equal(Tenant.ToString(), record.ResourceId);
        Assert.Equal(Tenant, record.TargetTenantId);
        Assert.Equal(Reason, record.Reason);
        Assert.Equal(expectedAfter, record.AfterJson);
    }

    [Fact]
    public async Task A_repair_for_every_office_records_no_target_tenant()
    {
        var bus = new CapturingBus();

        var result = await BackfillSealedAuditLinesHandler.Handle(
            new BackfillSealedAuditLinesCommand(null, true, Reason, Operator),
            new OneSealedGap(),
            null!,
            new CountingUnitOfWork(),
            bus,
            NullLogger<BackfillSealedAuditLinesCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = SingleAudit(bus);
        Assert.Equal(SignatureOperatorAudit.SealedAuditLinesBackfilled, record.Action);
        Assert.Equal("all-tenants", record.ResourceId);
        Assert.Null(record.TargetTenantId);
        Assert.Equal("{\"dryRun\":true,\"missingLines\":1,\"linesAdded\":0}", record.AfterJson);
    }

    [Fact]
    public async Task Reconcile_records_the_request_as_the_resource()
    {
        var request = ReconcileCompletionCommandTests.StrandedRequest();
        var bus = new CapturingBus();

        var result = await ReconcileCompletionHandler.Handle(
            new ReconcileCompletionCommand(request.TenantId, request.Id, false, true, Reason, Operator),
            new SingleRequestRepository(request),
            new CountingUnitOfWork(),
            bus,
            new FixedCorrelation(),
            new RecordingListCache(),
            NullLogger<ReconcileCompletionCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = SingleAudit(bus);
        Assert.Equal(SignatureOperatorAudit.CompletionReconciled, record.Action);
        Assert.Equal(SignatureOperatorAudit.RequestResource, record.ResourceType);
        Assert.Equal(request.Id.ToString(), record.ResourceId);
        Assert.Equal(request.TenantId, record.TargetTenantId);
        Assert.Equal("{\"dryRun\":true,\"completed\":true,\"status\":\"InProgress\"}", record.AfterJson);
    }

    [Fact]
    public async Task A_repair_with_an_invalid_reason_records_nothing()
    {
        var bus = new CapturingBus();

        var result = await BackfillCompletedAuditLinesHandler.Handle(
            new BackfillCompletedAuditLinesCommand(Tenant, true, "short", Operator),
            new TwoGapsStore(),
            TimeProvider.System,
            bus,
            NullLogger<BackfillCompletedAuditLinesCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Empty(bus.Messages.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    private static async Task<Result> ApplyConstraintsAsync(CapturingBus bus, PlatformOperatorStamp? stamp) =>
        await ApplyPlanConstraintsHandler.Handle(
            new ApplyPlanConstraintsCommand(
                Tenant,
                Guid.NewGuid(),
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                stamp
            ),
            new FixedSettings(TenantSignatureSettings.CreateForNewTenant(Tenant, "audit-secret").Value),
            new CountingUnitOfWork(),
            bus,
            new FixedCorrelation(),
            CancellationToken.None
        );

    private static PlatformOperatorActionRecordedIntegrationEvent SingleAudit(CapturingBus bus) =>
        Assert.Single(bus.Messages.OfType<PlatformOperatorActionRecordedIntegrationEvent>());

    private sealed class PlatformSettingsStore(SignaturePlatformSettings settings)
        : ISignaturePlatformSettingsRepository
    {
        public Task<SignaturePlatformSettings?> GetAsync(CancellationToken ct) =>
            Task.FromResult<SignaturePlatformSettings?>(settings);

        public Task<SignaturePlatformSettings?> GetForUpdateAsync(CancellationToken ct) =>
            Task.FromResult<SignaturePlatformSettings?>(settings);
    }

    private sealed class UncachedPlatformSettings(SignaturePlatformSettings settings)
        : ISignaturePlatformSettingsProvider
    {
        public Task<SignaturePlatformSettings> GetAsync(CancellationToken ct) => Task.FromResult(settings);

        public void Invalidate() { }
    }

    // Dos solicitudes sin línea: una con cadena vacía.
    private sealed class TwoGapsStore : ICompletedAuditBackfillStore
    {
        public Task<IReadOnlyList<CompletedAuditGap>> ListAsync(Guid? tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompletedAuditGap>>([
                new(Tenant, Guid.NewGuid(), DateTime.UtcNow, false, [], 0),
                new(Tenant, Guid.NewGuid(), DateTime.UtcNow, false, [], 3),
            ]);

        public Task<Result<bool>> AppendIfMissingAsync(
            CompletedAuditGap gap,
            object payload,
            CancellationToken ct = default
        ) => Task.FromResult(Result.Success(true));
    }

    private sealed class OneSealedGap : ISealedAuditGapQuery
    {
        public Task<IReadOnlyList<SealedAuditGap>> ListAsync(Guid? tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SealedAuditGap>>([
                new(Tenant, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, DateTime.UtcNow),
            ]);
    }
}
