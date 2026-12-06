using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Http;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Application.Templates.Commands;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;
using TaxVision.Scribe.Tests.Templates.Validation;

namespace TaxVision.Scribe.Tests.Templates.Commands;

// SCR-SEC-01: una oficina no sustituye un correo de identidad o seguridad, ni creando, ni versionando, ni publicando.
public sealed class TemplateOverrideProtectionTests
{
    private const string PasswordReset = "auth.password_reset";
    private static readonly Guid OfficeId = Guid.NewGuid();
    private static readonly TemplateKeyPolicy Policy = NotificationTemplateSeedSource.CreateKeyPolicy();

    private readonly FakeTemplateStorageService _storage = new();
    private readonly EmailLayout _systemLayout = EmailLayout
        .CreateNew(
            TemplateScope.System,
            null,
            LayoutKey.Create("system-base").Value,
            "System base",
            null,
            Guid.NewGuid(),
            DateTime.UtcNow
        )
        .Value;

    [Theory]
    [InlineData("auth.password_reset")]
    [InlineData("auth.password-reset.office")]
    [InlineData("auth.password-reset.operator")]
    [InlineData("auth.account-secured")]
    [InlineData("auth.otp_code")]
    [InlineData("auth.email_change")]
    [InlineData("auth.invitation")]
    [InlineData("auth.security_alert")]
    [InlineData("onboarding.otp_code")]
    [InlineData("sig.verification-challenge.v1")]
    [InlineData("task.form_access_code.v1")]
    public async Task Office_cannot_create_a_template_for_an_identity_or_security_key(string templateKey)
    {
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateEmailTemplateHandler.Handle(
            OfficeCreate(templateKey),
            new FakeEmailTemplateRepository(Template(TemplateScope.System, null, templateKey)),
            Policy,
            unitOfWork,
            new FakeMessageBus(),
            default
        );

        Assert.True(result.IsFailure);
        Assert.Equal("EmailTemplate.KeyNotOverridable", result.Error.Code);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Office_cannot_add_a_version_to_an_override_that_already_exists()
    {
        var existing = Template(TemplateScope.Tenant, OfficeId, PasswordReset);
        var unitOfWork = new FakeUnitOfWork();

        var result = await AddEmailTemplateDraftVersionHandler.Handle(
            new AddEmailTemplateDraftVersionCommand(
                existing.Id,
                OfficeId,
                false,
                "Reset",
                "<p>{{ reset_link }}</p>",
                null,
                null,
                _systemLayout.Id,
                1,
                [new VariableDefinitionInput("reset_link", VariableType.String, true, null, null)],
                Guid.NewGuid()
            ),
            new FakeEmailTemplateRepository(existing),
            new FakeEmailLayoutRepository(_systemLayout),
            _storage,
            Policy,
            unitOfWork,
            new FakeMessageBus(),
            default
        );

        Assert.True(result.IsFailure);
        Assert.Equal("EmailTemplate.KeyNotOverridable", result.Error.Code);
        Assert.Empty(existing.Versions);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Office_cannot_publish_an_override_that_already_exists()
    {
        var existing = Template(TemplateScope.Tenant, OfficeId, PasswordReset);
        var draft = AddDraft(existing, "<p>Hi</p>");
        var unitOfWork = new FakeUnitOfWork();

        var result = await PublishEmailTemplateVersionHandler.Handle(
            new PublishEmailTemplateVersionCommand(existing.Id, draft.Id, OfficeId, false, Guid.NewGuid()),
            new FakeEmailTemplateRepository(existing),
            _storage,
            new EmailHtmlSafetyValidator(),
            Policy,
            unitOfWork,
            new FakeMessageBus(),
            default
        );

        Assert.True(result.IsFailure);
        Assert.Equal("EmailTemplate.KeyNotOverridable", result.Error.Code);
        Assert.Equal(EmailVersionStatus.Draft, draft.Status);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Rejection_uses_the_stable_code_and_carries_the_key()
    {
        var result = await CreateEmailTemplateHandler.Handle(
            OfficeCreate(PasswordReset),
            new FakeEmailTemplateRepository(Template(TemplateScope.System, null, PasswordReset)),
            Policy,
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            default
        );

        Assert.True(result.IsFailure);
        Assert.Equal("EmailTemplate.KeyNotOverridable", result.Error.Code);
        Assert.NotNull(result.Error.Params);
        Assert.Equal(PasswordReset, result.Error.Params!["templateKey"]);
        Assert.Equal(StatusCodes.Status403Forbidden, result.Error.ToHttpStatusCode());
    }

    [Fact]
    public async Task Platform_admin_still_manages_system_templates()
    {
        var created = await CreateEmailTemplateHandler.Handle(
            new CreateEmailTemplateCommand(
                TemplateScope.System,
                null,
                true,
                PasswordReset,
                "Password reset",
                null,
                Guid.NewGuid()
            ),
            new FakeEmailTemplateRepository(Template(TemplateScope.System, null, "other.key")),
            Policy,
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            default
        );
        // SCR-011: una clave sembrada se cambia en el código; PlatformAdmin publica por API las que no siembra.
        var system = Template(TemplateScope.System, null, "custom.platform_notice");
        var draft = AddDraft(system, "<p>Hi</p>");
        var published = await PublishEmailTemplateVersionHandler.Handle(
            new PublishEmailTemplateVersionCommand(system.Id, draft.Id, null, true, Guid.NewGuid()),
            new FakeEmailTemplateRepository(system),
            _storage,
            new EmailHtmlSafetyValidator(),
            Policy,
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            default
        );

        Assert.True(created.IsSuccess);
        Assert.True(published.IsSuccess);
        Assert.Equal(EmailVersionStatus.Published, draft.Status);
    }

    private static CreateEmailTemplateCommand OfficeCreate(string templateKey) =>
        new(TemplateScope.Tenant, OfficeId, false, templateKey, "Office copy", null, Guid.NewGuid());

    private static EmailTemplate Template(TemplateScope scope, Guid? tenantId, string templateKey) =>
        EmailTemplate
            .CreateNew(
                scope,
                tenantId,
                TemplateKey.Create(templateKey).Value,
                "Template",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;

    private EmailTemplateVersion AddDraft(EmailTemplate template, string html)
    {
        var htmlFileId = Guid.NewGuid();
        _storage.Seed(htmlFileId, html);
        return template
            .AddDraftVersion(
                "Subject",
                "scribe/html",
                htmlFileId,
                null,
                null,
                null,
                null,
                null,
                null,
                _systemLayout.Id,
                1,
                [],
                DateTime.UtcNow
            )
            .Value;
    }
}
