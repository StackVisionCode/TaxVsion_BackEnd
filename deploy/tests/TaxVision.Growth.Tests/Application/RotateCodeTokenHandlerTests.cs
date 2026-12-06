using System.Text.RegularExpressions;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Codes.Application.Definitions.RotateCodeToken;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Growth.Tests.Application.Fakes;
using TaxVision.Growth.Tests.Domain;

namespace TaxVision.Growth.Tests.Application;

/// <summary>Cambiar el código de una promoción: el anterior deja de servir y el nuevo queda guardado cifrado.</summary>
public sealed class RotateCodeTokenHandlerTests
{
    private const string Reason = "Code leaked in a public post";
    private static readonly PlatformOperatorStamp Stamp = new(Guid.NewGuid(), "203.0.113.7", "trace-rotate");
    private readonly FakeCodeTokenVault _vault = new();
    private readonly FakeBusinessIdempotencyExecutor _idempotency = new();

    private Task<(
        BuildingBlocks.Results.Result<RotateCodeTokenResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Run(
        InMemoryCodeDefinitionRepository definitions,
        Guid codeId,
        string? newCode = null,
        string key = "rotate-1",
        string? reason = Reason
    ) =>
        RotateCodeTokenHandler.Handle(
            new RotateCodeTokenCommand(codeId, newCode, GrowthTestData.ActorId, key, reason, Stamp),
            definitions,
            new SpyCodeTokenHasher(),
            _vault,
            _idempotency,
            new FixedTimeProvider(new DateTimeOffset(GrowthTestData.NowUtc)),
            CancellationToken.None
        );

    [Fact]
    public async Task Without_a_new_code_one_is_generated_with_the_same_prefix()
    {
        var card = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'a');
        var oldHash = card.CodeHash;

        var (result, audit) = await Run(new InMemoryCodeDefinitionRepository(card), card.Id);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Matches(
            new Regex("^TV-[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{4}-[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{4}$"),
            result.Value.Code
        );
        Assert.NotEqual(oldHash, card.CodeHash);
        Assert.Equal(SpyCodeTokenHasher.HashWithoutObservation(result.Value.Code), card.CodeHash);
        Assert.Equal(result.Value.Code, _vault.Reveal(card.ProtectedToken!).Value);
        Assert.Equal(card.Display.ToString(), result.Value.Display);
        Assert.Equal($"{result.Value.Code[..4]}...{result.Value.Code[^4..]}", result.Value.Display);
        Assert.NotNull(audit);
        Assert.Equal(CodesOperatorAudit.TokenRotated, audit.Action);
        Assert.DoesNotContain(result.Value.Code, audit.AfterJson ?? string.Empty);
        Assert.DoesNotContain(result.Value.Code, result.Value.ToString());
    }

    [Fact]
    public async Task A_given_code_is_normalized_and_stored()
    {
        var card = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'a');

        var (result, _) = await Run(new InMemoryCodeDefinitionRepository(card), card.Id, "  spring-sale-2027 ");

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal("SPRING-SALE-2027", result.Value.Code);
        Assert.Equal(SpyCodeTokenHasher.HashWithoutObservation("SPRING-SALE-2027"), card.CodeHash);
        Assert.Equal("SPRI...2027", result.Value.Display);
    }

    [Fact]
    public async Task A_revoked_code_cannot_be_rotated()
    {
        var card = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'a');
        Assert.True(card.Revoke(GrowthTestData.ActorId, GrowthTestData.NowUtc).IsSuccess);

        var (result, audit) = await Run(new InMemoryCodeDefinitionRepository(card), card.Id);

        Assert.Equal("Codes.Definition.RotateNotAllowed", result.Error.Code);
        Assert.Null(audit);
        Assert.Null(card.ProtectedToken);
    }

    [Fact]
    public async Task A_replay_returns_the_same_code_without_rotating_again()
    {
        var card = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'a');
        var definitions = new InMemoryCodeDefinitionRepository(card);

        var first = await Run(definitions, card.Id);
        var replay = await Run(definitions, card.Id);

        Assert.Equal(first.Result.Value.Code, replay.Result.Value.Code);
        Assert.Null(replay.OperatorAudit);
        Assert.Equal(1, _idempotency.ExecutedBodyCount);
    }

    [Fact]
    public async Task A_tenant_code_or_a_missing_reason_is_rejected()
    {
        var tenantCard = GrowthTestData.CreateActivePercentageCode(
            ownerTenantId: GrowthTestData.ReferrerTenantId,
            ownerScope: CodeOwnerScope.Tenant,
            tenantScopeId: GrowthTestData.ReferrerTenantId,
            codeHashCharacter: 'a'
        );
        var platformCard = GrowthTestData.CreateActivePercentageCode(codeHashCharacter: 'b');

        var (tenant, _) = await Run(new InMemoryCodeDefinitionRepository(tenantCard), tenantCard.Id);
        var (noReason, _) = await Run(
            new InMemoryCodeDefinitionRepository(platformCard),
            platformCard.Id,
            reason: null
        );

        Assert.Equal("Codes.RotateToken.NotFound", tenant.Error.Code);
        Assert.Equal("Platform.ReasonInvalid", noReason.Error.Code);
    }
}
