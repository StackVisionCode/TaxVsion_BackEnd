using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Codes.Application.Definitions.DiscountCap;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Growth.Tests.Application.Fakes;
using TaxVision.Growth.Tests.Domain;

namespace TaxVision.Growth.Tests.Application;

/// <summary>Leer y cambiar el tope de descuento de los códigos (D-38) desde la consola.</summary>
public sealed class CodeDiscountCapHandlersTests
{
    private const string Reason = "Finance lowered the promo cap";
    private static readonly PlatformOperatorStamp Stamp = new(
        Guid.Parse("8b2e3f40-5c6d-4e7f-9a01-b2c3d4e5f6a8"),
        "203.0.113.7",
        "trace-cap"
    );
    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(GrowthTestData.NowUtc));

    [Fact]
    public async Task Without_a_row_the_cap_is_the_default()
    {
        var result = await GetCodeDiscountCapHandler.Handle(
            new GetCodeDiscountCapQuery(),
            new InMemoryCodeDiscountCapSettingsRepository(),
            CancellationToken.None
        );

        Assert.Equal(5_000, result.Value.MaxPercentageBasisPoints);
        Assert.Equal(10_000, result.Value.MaxFixedAmountCents);
        Assert.Equal("USD", result.Value.Currency);
        Assert.Null(result.Value.UpdatedByUserId);
    }

    [Fact]
    public async Task Updating_saves_the_cap_and_returns_the_operator_audit()
    {
        var repository = new InMemoryCodeDiscountCapSettingsRepository(CodeDiscountCapSettings.Defaults());
        var unitOfWork = new CountingUnitOfWork();

        var (result, audit) = await UpdateCodeDiscountCapHandler.Handle(
            new UpdateCodeDiscountCapCommand(GrowthTestData.ActorId, 4_000, 20_000, Reason, Stamp),
            repository,
            unitOfWork,
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(4_000, repository.Settings!.MaxPercentageBasisPoints);
        Assert.Equal(20_000, result.Value.MaxFixedAmountCents);
        Assert.Equal(GrowthTestData.ActorId, result.Value.UpdatedByUserId);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.NotNull(audit);
        Assert.Equal(CodesOperatorAudit.DiscountCapUpdated, audit.Action);
        Assert.Equal(CodeDiscountCapSettings.SingletonId.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task Updating_needs_a_reason_and_values_in_range()
    {
        var repository = new InMemoryCodeDiscountCapSettingsRepository();
        var unitOfWork = new CountingUnitOfWork();

        var (withoutReason, _) = await UpdateCodeDiscountCapHandler.Handle(
            new UpdateCodeDiscountCapCommand(GrowthTestData.ActorId, 4_000, 20_000, null, Stamp),
            repository,
            unitOfWork,
            Clock,
            CancellationToken.None
        );
        var (outOfRange, audit) = await UpdateCodeDiscountCapHandler.Handle(
            new UpdateCodeDiscountCapCommand(GrowthTestData.ActorId, 10_001, 20_000, Reason, Stamp),
            repository,
            unitOfWork,
            Clock,
            CancellationToken.None
        );

        Assert.True(withoutReason.IsFailure);
        Assert.Equal("Codes.DiscountCap.OutOfRange", outOfRange.Error.Code);
        Assert.Null(audit);
        Assert.Null(repository.Settings);
        Assert.Equal(0, unitOfWork.Saves);
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        internal int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }
}
