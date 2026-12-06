using BuildingBlocks.Entitlements;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Settings.Commands.ApplyPlanConstraints;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Tests.Application.Offboarding;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Application;

/// <summary>
/// DV2-15: la excepción comercial por oficina vive solo en Subscription. El techo por oficina de Signature rechaza
/// las claves del catálogo de entitlements; quitar una excepción vieja (todo nulo) sigue funcionando.
/// </summary>
public sealed class SignatureConstraintsTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    public static TheoryData<string, ApplyPlanConstraintsCommand> CommercialFields =>
        new()
        {
            { "signature.max_documents_per_request", Command() with { MaxDocumentsPerRequest = 5 } },
            { "signature.max_signers_per_request", Command() with { MaxSignersPerRequest = 4 } },
            { "signature.max_pdf_bytes", Command() with { MaxAllowedPdfBytes = 1_048_576 } },
            { "signature.max_pages_per_document", Command() with { MaxAllowedPages = 50 } },
            { "signature.min_retention_years", Command() with { MinRetentionYears = 7 } },
            { "signature.purge_allowed", Command() with { PurgeAllowed = true } },
            { "signature.channels", Command() with { AllowedChannels = VerificationChannel.Email } },
            { "signature.max_token_hours", Command() with { MaxTokenExpirationHours = 48 } },
        };

    [Theory]
    [MemberData(nameof(CommercialFields))]
    public async Task Rejects_commercial_keys(string key, ApplyPlanConstraintsCommand command)
    {
        var settings = TenantSignatureSettings.CreateForNewTenant(Tenant, "constraints-secret").Value;
        var unitOfWork = new CountingUnitOfWork();
        var bus = new CapturingBus();

        var result = await HandleAsync(command, settings, unitOfWork, bus);

        Assert.True(result.IsFailure);
        Assert.Equal("Constraints.CommercialKeyNotAllowed", result.Error.Code);
        Assert.Contains(key, result.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(bus.Messages);
        Assert.Equal(SignaturePlanConstraints.None(), settings.PlanConstraints);
    }

    [Theory]
    [MemberData(nameof(CommercialFields))]
    public void Rejected_keys_are_entitlement_keys(string key, ApplyPlanConstraintsCommand command)
    {
        Assert.NotNull(command);
        Assert.NotNull(EntitlementKeyRegistry.Find(key));
    }

    [Fact]
    public async Task Clearing_the_exception_still_works()
    {
        var settings = TenantSignatureSettings.CreateForNewTenant(Tenant, "constraints-secret").Value;
        var unitOfWork = new CountingUnitOfWork();
        var bus = new CapturingBus();

        var result = await HandleAsync(Command(), settings, unitOfWork, bus);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Single(bus.Messages.OfType<SignaturePlanConstraintsUpdatedIntegrationEvent>());
    }

    private static ApplyPlanConstraintsCommand Command() =>
        new(Tenant, Guid.NewGuid(), null, null, null, null, null, null, null, null);

    private static async Task<Result> HandleAsync(
        ApplyPlanConstraintsCommand command,
        TenantSignatureSettings settings,
        CountingUnitOfWork unitOfWork,
        CapturingBus bus
    ) =>
        await ApplyPlanConstraintsHandler.Handle(
            command,
            new FixedSettings(settings),
            unitOfWork,
            bus,
            new FixedCorrelation(),
            CancellationToken.None
        );
}
