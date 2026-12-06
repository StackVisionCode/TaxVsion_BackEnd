using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// Política de remitente de cada plantilla sembrada (SCR-003/004/005/016, SCR-PA). El remitente ya no lo
/// decide el nombre del layout: cada clave declara su política y el layout sale de ella.
/// </summary>
public sealed class SenderPolicyCatalogTests
{
    private static readonly IReadOnlyList<NotificationTemplateSeed> EmailSeeds =
    [
        .. NotificationTemplateSeedSource.All.Where(seed => seed.Channel == TemplateChannel.Email),
    ];

    private static readonly TemplateKeyPolicy Policy = NotificationTemplateSeedSource.CreateKeyPolicy();

    [Fact]
    public void Every_email_seed_declares_a_sender_policy()
    {
        var missing = EmailSeeds.Where(seed => seed.SenderPolicy is null).Select(seed => seed.TemplateKey).ToList();

        Assert.True(missing.Count == 0, $"Without sender policy: {string.Join(", ", missing)}");
    }

    [Theory]
    [InlineData("auth.password_reset")]
    [InlineData("auth.password-reset.office")]
    [InlineData("auth.password-reset.operator")]
    [InlineData("auth.account-secured")]
    [InlineData("auth.otp_code")]
    [InlineData("auth.email_change")]
    [InlineData("auth.invitation")]
    [InlineData("auth.security_alert")]
    [InlineData("auth.tenant_recovery")]
    [InlineData("auth.welcome")]
    [InlineData("onboarding.otp_code")]
    [InlineData("sig.verification-challenge.v1")]
    [InlineData("task.form_access_code.v1")]
    [InlineData("demo.verification_code.v1")]
    public void Identity_and_security_keys_are_system_only(string templateKey)
    {
        Assert.Equal(SenderPolicy.SystemOnly, PolicyOf(templateKey));
        Assert.Equal("system-base", SeedOf(templateKey).LayoutKey);
    }

    [Theory]
    [InlineData("auth.password-change-required")]
    [InlineData("auth.password-changed")]
    public void Password_change_notices_are_system_only(string templateKey)
    {
        // SCR-003: hoy salen del buzón de la oficina por vivir sobre tenant-base.
        Assert.Equal(SenderPolicy.SystemOnly, PolicyOf(templateKey));
        Assert.Equal("system-base", SeedOf(templateKey).LayoutKey);
    }

    [Theory]
    [InlineData("sig.invitation.v1")]
    [InlineData("sig.reminder.v1")]
    [InlineData("sig.completed.v1")]
    [InlineData("sig.partial_copy.v1")]
    [InlineData("sig.expired.v1")]
    [InlineData("sig.declined.v1")]
    [InlineData("storage.share_invited.v1")]
    [InlineData("task.form_access_link.v1")]
    [InlineData("communication.meeting.invitation")]
    [InlineData("calendar.appointment_scheduled.v1")]
    public void Account_and_document_access_links_are_never_office_preferred(string templateKey)
    {
        // Firma, documentos, formularios de externos, citas y reuniones: sistema con la marca de la oficina.
        Assert.Equal(SenderPolicy.SystemBranded, PolicyOf(templateKey));
        Assert.Equal("tenant-base", SeedOf(templateKey).LayoutKey);
    }

    [Fact]
    public void Invoice_stays_office_preferred_and_is_not_overridable()
    {
        // SCR-016: la factura no retrocede de carril; su enlace de pago no la hace sustituible.
        var invoice = TemplateKey.Create("billing.invoice_sent").Value;

        Assert.Equal(SenderPolicy.OfficePreferred, PolicyOf("billing.invoice_sent"));
        Assert.Equal("tenant-base", SeedOf("billing.invoice_sent").LayoutKey);
        Assert.False(Policy.CanTenantOverride(invoice));
    }

    [Fact]
    public void Office_preferred_keys_are_the_ones_of_the_matrix()
    {
        string[] expected =
        [
            "billing.invoice_sent",
            "calendar.booking_declined.v1",
            "task.client_request_created.v1",
            "task.client_request_document_rejected.v1",
            "task.form_attachment_rejected.v1",
            "task.form_request_assigned.v1",
            "task.form_request_completed.v1",
            "task.form_request_reminder.v1",
            "task.form_request_returned.v1",
            "task.waiting_on_client.v1",
        ];

        var actual = EmailSeeds
            .Where(seed => seed.SenderPolicy == SenderPolicy.OfficePreferred)
            .Select(seed => seed.TemplateKey)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Only_office_preferred_keys_may_be_overridable()
    {
        var wrong = EmailSeeds
            .Where(seed => seed.Overridable && seed.SenderPolicy != SenderPolicy.OfficePreferred)
            .Select(seed => seed.TemplateKey)
            .ToList();

        Assert.Empty(wrong);
    }

    [Fact]
    public void The_layout_follows_the_policy()
    {
        foreach (var seed in EmailSeeds)
        {
            var expected = seed.SenderPolicy == SenderPolicy.SystemOnly ? "system-base" : "tenant-base";
            Assert.True(expected == seed.LayoutKey, $"{seed.TemplateKey}: {seed.LayoutKey} for {seed.SenderPolicy}");
        }
    }

    [Fact]
    public void The_key_policy_answers_the_declared_policy_and_nothing_for_unknown_keys()
    {
        Assert.Equal(SenderPolicy.SystemBranded, Policy.SenderPolicyFor(TemplateKey.Create("sig.invitation.v1").Value));
        Assert.Null(Policy.SenderPolicyFor(TemplateKey.Create("custom.unknown_key").Value));
    }

    private static NotificationTemplateSeed SeedOf(string templateKey) =>
        EmailSeeds.First(seed => seed.TemplateKey == templateKey);

    private static SenderPolicy? PolicyOf(string templateKey) => SeedOf(templateKey).SenderPolicy;
}
