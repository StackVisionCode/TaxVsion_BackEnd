using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Codes.Application.Definitions.RevealCodeToken;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Growth.Tests.Application.Fakes;
using TaxVision.Growth.Tests.Domain;

namespace TaxVision.Growth.Tests.Application;

/// <summary>Ver el código guardado de una promoción de plataforma; queda en la auditoría sin el código.</summary>
public sealed class RevealCodeTokenHandlerTests
{
    private const string Token = "GIFT-7K3Q9M2X";
    private static readonly PlatformOperatorStamp Stamp = new(Guid.NewGuid(), "203.0.113.7", "trace-reveal");
    private readonly FakeCodeTokenVault _vault = new();

    private Task<(
        BuildingBlocks.Results.Result<RevealCodeTokenResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Run(CodeDefinition card, string? reason = null) =>
        RevealCodeTokenHandler.Handle(
            new RevealCodeTokenQuery(card.Id, GrowthTestData.ActorId, reason, Stamp),
            new InMemoryCodeDefinitionRepository(card),
            _vault,
            CancellationToken.None
        );

    [Fact]
    public async Task A_stored_code_is_revealed_and_audited_without_the_code()
    {
        var card = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'a');
        Assert.True(card.StoreProtectedToken(_vault.Protect(Token)).IsSuccess);

        var (result, audit) = await Run(card);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(Token, result.Value.Code);
        Assert.NotNull(audit);
        Assert.Equal(CodesOperatorAudit.TokenRevealed, audit.Action);
        Assert.Equal(card.Id.ToString(), audit.ResourceId);
        Assert.True(audit.IsSensitiveRead);
        Assert.DoesNotContain(Token, audit.AfterJson ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Token, result.Value.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_code_without_a_stored_value_cannot_be_revealed()
    {
        var card = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'a');

        var (result, audit) = await Run(card);

        Assert.Equal("Codes.RevealToken.NotStored", result.Error.Code);
        Assert.Null(audit);
    }

    [Fact]
    public async Task A_tenant_code_is_not_revealed()
    {
        var card = GrowthTestData.CreateActivePercentageCode(
            ownerTenantId: GrowthTestData.ReferrerTenantId,
            ownerScope: CodeOwnerScope.Tenant,
            tenantScopeId: GrowthTestData.ReferrerTenantId,
            codeHashCharacter: 'a'
        );
        Assert.True(card.StoreProtectedToken(_vault.Protect(Token)).IsSuccess);

        var (result, audit) = await Run(card);

        Assert.Equal("Codes.RevealToken.NotFound", result.Error.Code);
        Assert.Null(audit);
    }

    [Fact]
    public async Task The_reason_is_optional_and_travels_when_given()
    {
        var card = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'a');
        Assert.True(card.StoreProtectedToken(_vault.Protect(Token)).IsSuccess);

        var (withoutReason, _) = await Run(card);
        var (withReason, audit) = await Run(card, "Sending the card to a partner");

        Assert.True(withoutReason.IsSuccess);
        Assert.True(withReason.IsSuccess);
        Assert.Equal("Sending the card to a partner", audit!.Reason);
    }
}
