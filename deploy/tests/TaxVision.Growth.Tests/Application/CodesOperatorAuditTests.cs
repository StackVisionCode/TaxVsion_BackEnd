using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Definitions.ActivateCode;
using TaxVision.Codes.Application.Definitions.Admin;
using TaxVision.Codes.Application.Definitions.CreateCodeDefinition;
using TaxVision.Codes.Application.Definitions.GetCodeDetails;
using TaxVision.Codes.Application.Definitions.PublishCodeRule;
using TaxVision.Codes.Application.Definitions.ReactivateCode;
using TaxVision.Codes.Application.Definitions.RevokeCode;
using TaxVision.Codes.Application.Definitions.SendGiftcard;
using TaxVision.Codes.Application.Definitions.SuspendCode;
using TaxVision.Codes.Application.Definitions.UpdateCodeScopes;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Codes.Domain.ValueObjects;
using TaxVision.Growth.Tests.Application.Fakes;
using TaxVision.Growth.Tests.Domain;

namespace TaxVision.Growth.Tests.Application;

/// <summary>
/// V2-F2-L06: las acciones de operador sobre códigos devuelven un registro de auditoría de plataforma (Wolverine lo
/// publica en cascada). Solo con sello, solo si el cambio prospera y nunca dos veces por la misma clave.
/// </summary>
public sealed class CodesOperatorAuditTests
{
    private const string Token = "GIFT-7K3Q9M2X";
    private const string Reason = "Requested by the office";
    private static readonly PlatformOperatorStamp Stamp = new(
        Guid.Parse("8b2e3f40-5c6d-4e7f-9a01-b2c3d4e5f6a8"),
        "203.0.113.7",
        "trace-ops"
    );
    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(GrowthTestData.NowUtc));

    [Fact]
    public async Task Stamped_activation_returns_one_record_for_the_definition()
    {
        var (definitions, codeId) = await CreatedDraftAsync();

        var (result, audit) = await ActivateCodeHandler.Handle(
            new ActivateCodeCommand(PlatformTenant.Id, codeId, GrowthTestData.ActorId, "activate-1", Reason, Stamp),
            definitions,
            new FakeBusinessIdempotencyExecutor(),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.NotNull(audit);
        Assert.Equal(CodesOperatorAudit.Activated, audit.Action);
        Assert.Equal(CodesOperatorAudit.CodeDefinitionResource, audit.ResourceType);
        Assert.Equal(codeId.ToString(), audit.ResourceId);
        Assert.Null(audit.TargetTenantId);
        Assert.Equal(Stamp.OperatorUserId, audit.OperatorUserId);
        Assert.Equal("Growth", audit.SourceService);
        Assert.Equal("trace-ops", audit.CorrelationId);
        Assert.False(audit.IsSensitiveRead);
        Assert.Contains("Active", audit.AfterJson);
    }

    [Fact]
    public async Task Creating_a_tenant_code_targets_that_tenant_and_keeps_the_token_out()
    {
        var tenant = GrowthTestData.ReferrerTenantId;

        var (result, audit) = await CreateCodeDefinitionHandler.Handle(
            CreateCommand(tenant, CodeOwnerScope.Tenant, tenant, "create-tenant-1") with
            {
                Reason = Reason,
                Operator = Stamp,
            },
            new InMemoryCodeDefinitionRepository(),
            new SpyCodeTokenHasher(),
            new FakeCodeTokenVault(),
            new FakeBusinessIdempotencyExecutor(),
            Clock,
            new InMemoryCodeDiscountCapSettingsRepository(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.NotNull(audit);
        Assert.Equal(CodesOperatorAudit.DefinitionCreated, audit.Action);
        Assert.Equal(result.Value.CodeDefinitionId.ToString(), audit.ResourceId);
        Assert.Equal(tenant, audit.TargetTenantId);
        Assert.DoesNotContain("TENANT-CODE-1234", audit.AfterJson ?? string.Empty);
        Assert.DoesNotContain("Operator audit code", audit.AfterJson ?? string.Empty);
    }

    [Fact]
    public async Task Without_a_stamp_there_is_no_record()
    {
        var (definitions, codeId) = await CreatedDraftAsync();

        var (result, audit) = await ActivateCodeHandler.Handle(
            new ActivateCodeCommand(PlatformTenant.Id, codeId, GrowthTestData.ActorId, "activate-1"),
            definitions,
            new FakeBusinessIdempotencyExecutor(),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Null(audit);
    }

    [Fact]
    public async Task A_failed_change_returns_no_record()
    {
        var (result, audit) = await SuspendCodeHandler.Handle(
            new SuspendCodeCommand(
                PlatformTenant.Id,
                Guid.NewGuid(),
                GrowthTestData.ActorId,
                "suspend-1",
                Reason,
                Stamp
            ),
            new InMemoryCodeDefinitionRepository(),
            new FakeBusinessIdempotencyExecutor(),
            Clock,
            CancellationToken.None
        );

        Assert.Equal("Codes.SuspendCode.NotFound", result.Error.Code);
        Assert.Null(audit);
    }

    [Fact]
    public async Task An_idempotent_replay_does_not_record_again()
    {
        var (definitions, codeId) = await CreatedDraftAsync();
        var idempotency = new FakeBusinessIdempotencyExecutor();
        var command = new ActivateCodeCommand(
            PlatformTenant.Id,
            codeId,
            GrowthTestData.ActorId,
            "activate-1",
            Reason,
            Stamp
        );

        var first = await ActivateCodeHandler.Handle(command, definitions, idempotency, Clock, CancellationToken.None);
        var replay = await ActivateCodeHandler.Handle(command, definitions, idempotency, Clock, CancellationToken.None);

        Assert.NotNull(first.OperatorAudit);
        Assert.True(replay.Result.IsSuccess);
        Assert.Null(replay.OperatorAudit);
        Assert.Equal(1, idempotency.ExecutedBodyCount);
    }

    [Fact]
    public async Task Sending_a_gift_card_records_without_recipient_data()
    {
        var card = GrowthTestData.CreateActivePercentageCode(basisPoints: 2_000, codeHashCharacter: 'a');

        var (result, audit) = await SendGiftcardHandler.Handle(
            new SendGiftcardCommand(
                card.Id,
                Token,
                "friend@example.com",
                "Friend Name",
                "Enjoy it",
                GrowthTestData.ActorId,
                Reason,
                Stamp
            ),
            new InMemoryCodeDefinitionRepository(card),
            new MatchingHasher(card),
            new FakeCodeTokenVault(),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.NotNull(audit);
        Assert.Equal(CodesOperatorAudit.GiftcardSent, audit.Action);
        Assert.Equal(card.Id.ToString(), audit.ResourceId);
        var after = audit.AfterJson ?? string.Empty;
        Assert.DoesNotContain("friend@example.com", after);
        Assert.DoesNotContain("Friend Name", after);
        Assert.DoesNotContain("Enjoy it", after);
        Assert.DoesNotContain(Token, after, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too short")]
    public async Task A_stamped_activation_without_a_valid_reason_is_rejected(string? reason)
    {
        var (definitions, codeId) = await CreatedDraftAsync();

        var (result, audit) = await ActivateCodeHandler.Handle(
            new ActivateCodeCommand(PlatformTenant.Id, codeId, GrowthTestData.ActorId, "activate-1", reason, Stamp),
            definitions,
            new FakeBusinessIdempotencyExecutor(),
            Clock,
            CancellationToken.None
        );

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Null(audit);
        Assert.Equal(
            CodeDefinitionStatus.Draft,
            (await definitions.GetOwnedByIdAsync(PlatformTenant.Id, codeId))!.Status
        );
    }

    [Fact]
    public async Task The_operator_reason_travels_in_the_record()
    {
        var (definitions, codeId) = await CreatedDraftAsync();

        var (_, audit) = await ActivateCodeHandler.Handle(
            new ActivateCodeCommand(PlatformTenant.Id, codeId, GrowthTestData.ActorId, "activate-1", Reason, Stamp),
            definitions,
            new FakeBusinessIdempotencyExecutor(),
            Clock,
            CancellationToken.None
        );

        Assert.NotNull(audit);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task Every_stamped_code_write_needs_the_operator_reason()
    {
        var (definitions, codeId) = await CreatedDraftAsync();
        var idempotency = new FakeBusinessIdempotencyExecutor();
        var card = GrowthTestData.CreateActivePercentageCode(basisPoints: 2_000, codeHashCharacter: 'a');
        var actor = GrowthTestData.ActorId;

        var created = await CreateCodeDefinitionHandler.Handle(
            CreateCommand(PlatformTenant.Id, CodeOwnerScope.Platform, null, "create-2") with
            {
                Operator = Stamp,
            },
            definitions,
            new SpyCodeTokenHasher(),
            new FakeCodeTokenVault(),
            idempotency,
            Clock,
            new InMemoryCodeDiscountCapSettingsRepository(),
            CancellationToken.None
        );
        var sent = await SendGiftcardHandler.Handle(
            new SendGiftcardCommand(card.Id, Token, "friend@example.com", null, null, actor, Operator: Stamp),
            new InMemoryCodeDefinitionRepository(card),
            new MatchingHasher(card),
            new FakeCodeTokenVault(),
            Clock,
            CancellationToken.None
        );
        var revoked = await RevokeCodeHandler.Handle(
            new RevokeCodeCommand(PlatformTenant.Id, codeId, actor, "revoke-1", Operator: Stamp),
            definitions,
            idempotency,
            Clock,
            CancellationToken.None
        );
        var suspended = await SuspendCodeHandler.Handle(
            new SuspendCodeCommand(PlatformTenant.Id, codeId, actor, "suspend-2", Operator: Stamp),
            definitions,
            idempotency,
            Clock,
            CancellationToken.None
        );
        var reactivated = await ReactivateCodeHandler.Handle(
            new ReactivateCodeCommand(PlatformTenant.Id, codeId, actor, "reactivate-1", Operator: Stamp),
            definitions,
            idempotency,
            Clock,
            CancellationToken.None
        );
        var published = await PublishCodeRuleHandler.Handle(
            new PublishCodeRuleCommand(
                PlatformTenant.Id,
                codeId,
                CodeBenefitType.Percentage,
                2_500,
                FixedAmountCents: null,
                FixedAmountCurrency: null,
                MinimumPurchaseAmountCents: null,
                MinimumPurchaseCurrency: null,
                AllowStacking: false,
                CodeDurationKind.Once,
                DurationMonths: null,
                actor,
                "publish-1",
                Operator: Stamp
            ),
            definitions,
            idempotency,
            Clock,
            new InMemoryCodeDiscountCapSettingsRepository(),
            CancellationToken.None
        );
        var scoped = await UpdateCodeScopesHandler.Handle(
            new UpdateCodeScopesCommand(PlatformTenant.Id, codeId, [], actor, "scopes-1", Operator: Stamp),
            definitions,
            idempotency,
            Clock,
            CancellationToken.None
        );

        Assert.All(
            new[]
            {
                created.Result.IsFailure ? created.Result.Error.Code : "ok",
                sent.Result.IsFailure ? sent.Result.Error.Code : "ok",
                revoked.Result.IsFailure ? revoked.Result.Error.Code : "ok",
                suspended.Result.IsFailure ? suspended.Result.Error.Code : "ok",
                reactivated.Result.IsFailure ? reactivated.Result.Error.Code : "ok",
                published.Result.IsFailure ? published.Result.Error.Code : "ok",
                scoped.Result.IsFailure ? scoped.Result.Error.Code : "ok",
            },
            code => Assert.Equal("Platform.ReasonInvalid", code)
        );
        Assert.Equal(0, idempotency.ExecutedBodyCount);
    }

    [Fact]
    public async Task Listing_redemptions_is_a_sensitive_read()
    {
        var codeId = Guid.NewGuid();

        var (result, audit) = await CodeAdminQueryHandler.Handle(
            new ListCodeRedemptionsQuery(codeId, 2, 10, Stamp),
            new RedemptionsReadModel(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.NotNull(audit);
        Assert.Equal(CodesOperatorAudit.RedemptionsViewed, audit.Action);
        Assert.Equal(codeId.ToString(), audit.ResourceId);
        Assert.True(audit.IsSensitiveRead);
        Assert.Contains("\"rows\":1", audit.AfterJson);
    }

    [Fact]
    public async Task Listing_redemptions_without_a_stamp_has_no_record()
    {
        var (result, audit) = await CodeAdminQueryHandler.Handle(
            new ListCodeRedemptionsQuery(Guid.NewGuid()),
            new RedemptionsReadModel(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Null(audit);
    }

    private static async Task<(InMemoryCodeDefinitionRepository Definitions, Guid CodeId)> CreatedDraftAsync()
    {
        var definitions = new InMemoryCodeDefinitionRepository();
        var (created, _) = await CreateCodeDefinitionHandler.Handle(
            CreateCommand(PlatformTenant.Id, CodeOwnerScope.Platform, null, "create-1"),
            definitions,
            new SpyCodeTokenHasher(),
            new FakeCodeTokenVault(),
            new FakeBusinessIdempotencyExecutor(),
            Clock,
            new InMemoryCodeDiscountCapSettingsRepository(),
            CancellationToken.None
        );
        Assert.True(created.IsSuccess, created.IsFailure ? created.Error.Code : null);
        return (definitions, created.Value.CodeDefinitionId);
    }

    private static CreateCodeDefinitionCommand CreateCommand(
        Guid ownerTenantId,
        CodeOwnerScope ownerScope,
        Guid? tenantScopeId,
        string idempotencyKey
    ) =>
        new(
            ownerTenantId,
            ownerScope,
            tenantScopeId,
            "Operator audit code",
            CodeKind.Promotional,
            "TENANT-CODE-1234",
            CodeBenefitType.Percentage,
            1_000,
            FixedAmountCents: null,
            FixedAmountCurrency: null,
            MinimumPurchaseAmountCents: null,
            MinimumPurchaseCurrency: null,
            AllowStacking: false,
            GrowthTestData.NowUtc.AddDays(-1),
            GrowthTestData.NowUtc.AddDays(30),
            100,
            10,
            2,
            Scopes: null,
            GrowthTestData.ActorId,
            idempotencyKey
        );

    /// <summary>Reconoce solo el código de prueba como el de la tarjeta.</summary>
    private sealed class MatchingHasher(CodeDefinition card) : ICodeTokenHasher
    {
        public BuildingBlocks.Results.Result<CodeTokenHash> Hash(string codeToken) =>
            string.Equals(codeToken.Trim(), Token, StringComparison.OrdinalIgnoreCase)
                ? BuildingBlocks.Results.Result.Success(card.CodeHash)
                : CodeTokenHash.Create(new string('f', 64));
    }

    private sealed class RedemptionsReadModel : ICodeAdminReadModel
    {
        public Task<PagedResult<CodeDefinitionDetailsResponse>> ListPlatformDefinitionsAsync(
            int page,
            int size,
            string? status,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<CodeDefinitionDetailsResponse>([], page, size, 0));

        public Task<PagedResult<CodeRedemptionRow>?> ListRedemptionsAsync(
            Guid codeDefinitionId,
            int page,
            int size,
            CancellationToken ct = default
        ) =>
            Task.FromResult<PagedResult<CodeRedemptionRow>?>(
                new PagedResult<CodeRedemptionRow>(
                    [
                        new CodeRedemptionRow(
                            Guid.NewGuid(),
                            codeDefinitionId,
                            GrowthTestData.RefereeTenantId,
                            Guid.NewGuid(),
                            10_000,
                            1_000,
                            9_000,
                            "USD",
                            false,
                            GrowthTestData.NowUtc
                        ),
                    ],
                    page,
                    size,
                    1
                )
            );
    }
}
