using BuildingBlocks.Persistence;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Templates.Commands.UpdateDefaults;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Templates;

namespace TaxVision.Signature.Tests.Application.Templates;

// F1-06 (SP-20): apagar el consentimiento de una plantilla es decisión de un administrador.
public sealed class UpdateTemplateDefaultsHandlerTests
{
    [Fact]
    public async Task An_employee_cannot_turn_consent_off()
    {
        var template = NewTemplate();
        var unitOfWork = new CountingUnitOfWork();

        var result = await Run(template, requiresConsent: false, actorIsAdmin: false, unitOfWork);

        Assert.True(result.IsFailure);
        Assert.Equal("Signature.Template.ConsentChangeRequiresAdmin", result.Error.Code);
        Assert.True(template.RequiresConsent);
        Assert.Equal(0, unitOfWork.Saves);
    }

    [Fact]
    public async Task An_administrator_can_turn_consent_off()
    {
        var template = NewTemplate();

        var result = await Run(template, requiresConsent: false, actorIsAdmin: true, new CountingUnitOfWork());

        Assert.True(result.IsSuccess);
        Assert.False(template.RequiresConsent);
    }

    [Fact]
    public async Task An_employee_can_still_change_other_defaults()
    {
        var template = NewTemplate();

        var result = await Run(template, requiresConsent: true, actorIsAdmin: false, new CountingUnitOfWork());

        Assert.True(result.IsSuccess);
        Assert.True(template.RequiresConsent);
    }

    private static Task<BuildingBlocks.Results.Result> Run(
        SignatureTemplate template,
        bool requiresConsent,
        bool actorIsAdmin,
        CountingUnitOfWork unitOfWork
    ) =>
        UpdateTemplateDefaultsHandler.Handle(
            new UpdateTemplateDefaultsCommand(
                template.TenantId,
                template.Id,
                48,
                false,
                requiresConsent,
                false,
                false,
                false,
                false,
                24,
                false,
                PartialCopyAudienceKind.All,
                null,
                true,
                ActorIsAdmin: actorIsAdmin
            ),
            new Templates(template),
            new FixedSignatureLimitsResolver(),
            unitOfWork,
            CancellationToken.None
        );

    private static SignatureTemplate NewTemplate() =>
        SignatureTemplate
            .CreateDraft(
                TestSignatureLimits.Default,
                tenantId: Guid.NewGuid(),
                createdByUserId: Guid.NewGuid(),
                title: "Engagement letter",
                description: null,
                category: "Engagement",
                defaultTokenExpirationHours: 72,
                requiresSequentialSigning: false,
                requiresConsent: true,
                generateCertificate: false,
                baseDocumentFileId: Guid.NewGuid()
            )
            .Value;

    private sealed class Templates(SignatureTemplate template) : ISignatureTemplateRepository
    {
        public Task<SignatureTemplate?> GetByIdAsync(Guid tenantId, Guid templateId, CancellationToken ct = default) =>
            Task.FromResult<SignatureTemplate?>(template);

        public Task AddAsync(SignatureTemplate value, CancellationToken ct = default) => Task.CompletedTask;

        public void Remove(SignatureTemplate value) { }
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }
}
