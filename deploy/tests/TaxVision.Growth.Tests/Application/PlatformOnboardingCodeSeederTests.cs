using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Codes.Application.Definitions.Seeding;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Codes.Domain.ValueObjects;
using TaxVision.Growth.Tests.Application.Fakes;
using TaxVision.Growth.Tests.Domain;

namespace TaxVision.Growth.Tests.Application;

/// <summary>Los códigos de demo quedan guardados cifrados, también los que se sembraron antes.</summary>
public sealed class PlatformOnboardingCodeSeederTests
{
    private readonly FakeCodeTokenVault _vault = new();
    private readonly SpyCodeTokenHasher _hasher = new();
    private readonly CountingUnitOfWork _unitOfWork = new();

    [Fact]
    public async Task An_existing_seed_without_a_stored_code_gets_it()
    {
        var existing = SeededBefore("WELCOME20");
        var definitions = new InMemoryCodeDefinitionRepository(existing);

        await Seed(definitions);

        Assert.Equal("WELCOME20", _vault.Reveal(existing.ProtectedToken!).Value);
        Assert.Equal(4, definitions.Definitions.Count);
        Assert.All(definitions.Definitions, definition => Assert.NotNull(definition.ProtectedToken));
        Assert.Equal(CodeDefinitionStatus.Active, existing.Status);
    }

    [Fact]
    public async Task Seeding_again_changes_nothing()
    {
        var definitions = new InMemoryCodeDefinitionRepository();
        await Seed(definitions);
        var stored = definitions.Definitions.ToDictionary(definition => definition.Id, d => d.ProtectedToken);
        var saves = _unitOfWork.Saves;

        await Seed(definitions);

        Assert.Equal(4, definitions.Definitions.Count);
        Assert.All(definitions.Definitions, d => Assert.Equal(stored[d.Id], d.ProtectedToken));
        Assert.Equal(saves, _unitOfWork.Saves);
    }

    private Task Seed(InMemoryCodeDefinitionRepository definitions) =>
        PlatformOnboardingCodeSeeder.SeedAsync(definitions, _hasher, _vault, _unitOfWork, NullLogger.Instance);

    private static CodeDefinition SeededBefore(string token)
    {
        var definition = CodeDefinition
            .Create(
                PlatformTenant.Id,
                CodeOwnerScope.Platform,
                null,
                "Onboarding seed",
                CodeKind.Promotional,
                SpyCodeTokenHasher.HashWithoutObservation(token),
                CodeDisplay.FromToken(token).Value,
                GrowthTestData.NowUtc,
                null,
                null,
                null,
                null,
                PlatformTenant.Id,
                GrowthTestData.NowUtc
            )
            .Value;
        Assert.True(
            definition
                .PublishRuleVersion(
                    CodeBenefit.CreatePercentage(PercentageBasisPoints.Create(2_000).Value).Value,
                    null,
                    true,
                    PlatformTenant.Id,
                    GrowthTestData.NowUtc
                )
                .IsSuccess
        );
        Assert.True(definition.Activate(PlatformTenant.Id, GrowthTestData.NowUtc).IsSuccess);
        return definition;
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        internal int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }
}
