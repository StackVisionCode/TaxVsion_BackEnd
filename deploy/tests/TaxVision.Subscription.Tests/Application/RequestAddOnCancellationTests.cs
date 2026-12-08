using BuildingBlocks.Results;
using BuildingBlocks.Web.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns.Commands.CancelAddOn;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Tests.Domain;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Cancelar almacenamiento que la oficina todavía necesita pide confirmación; lo demás se cancela igual.</summary>
public sealed class RequestAddOnCancellationTests
{
    private const long Gib = 1024L * 1024 * 1024;
    private readonly Guid _tenantId = Guid.NewGuid();
    private int _cancelled;

    // Cuota de 150 GB con un paquete de 100 GB: sin él quedan 50 GB.
    [Theory]
    [InlineData(50L, false, null)]
    [InlineData(51L, false, "AddOn.CancelStorageNeedsConfirmation")]
    [InlineData(51L, true, null)]
    [InlineData(null, false, "AddOn.StorageUsageUnavailable")]
    [InlineData(null, true, null)]
    public async Task Storage_still_in_use_needs_confirmation(long? usedGb, bool accepted, string? expectedError)
    {
        var result = await CancelAsync(
            AddOnTierChangeTests.Pack("addon.storage.large", 10m, 100),
            usedGb,
            accepted,
            new OfficeHoldings(0, 150 * Gib)
        );

        Assert.Equal(expectedError, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(expectedError is null ? 1 : 0, _cancelled);
    }

    [Fact]
    public async Task An_add_on_without_storage_is_cancelled_without_measuring()
    {
        var result = await CancelAsync(
            AddOnTestCatalog.QuotaAddOn("pack.extra"),
            usedGb: null,
            accepted: false,
            new OfficeHoldings(0, null)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _cancelled);
    }

    [Fact]
    public void The_confirmation_is_a_conflict() =>
        Assert.Equal(409, RequestAddOnCancellationHandler.NeedsConfirmation.ToHttpStatusCode());

    private Task<Result> CancelAsync(AddOnDefinition definition, long? usedGb, bool accepted, OfficeHoldings holdings)
    {
        var addOn = AddOnTestCatalog.Owned(_tenantId, definition);
        var bus = new CapturingMessageBus
        {
            OnInvoke = (message, _) =>
            {
                Assert.Equal(addOn.Id, Assert.IsType<CancelAddOnCommand>(message).TenantAddOnId);
                _cancelled++;
                return Task.FromResult<object?>(Result.Success());
            },
        };
        return RequestAddOnCancellationHandler.Handle(
            new RequestAddOnCancellationCommand(_tenantId, addOn.Id, "not needed", Guid.NewGuid(), accepted),
            new FakeTenantAddOnRepo([addOn]),
            new FakeAddOnDefinitionRepository(definition),
            new FakeSubscriberMigrationReads(new() { [_tenantId] = holdings }),
            new FakeStorageUsageClient(new() { [_tenantId] = usedGb * Gib }),
            bus,
            CancellationToken.None
        );
    }
}
