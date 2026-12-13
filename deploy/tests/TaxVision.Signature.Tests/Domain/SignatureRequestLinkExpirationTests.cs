using System.Reflection;
using TaxVision.Signature.Domain.Platform;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Settings;

namespace TaxVision.Signature.Tests.Domain;

/// <summary>SP-19 (D-98): todo enlace de firma vence; 30 días por defecto y la oficina elige hasta el tope de plataforma.</summary>
public sealed class SignatureRequestLinkExpirationTests
{
    [Fact]
    public void A_new_office_gives_links_thirty_days()
    {
        Assert.Equal(720, TenantSignatureSettings.DefaultTokenExpirationHours);
        Assert.Equal(720, SignatureRequest.DefaultLinkLifetimeHours);
    }

    [Fact]
    public void A_draft_always_expires_even_if_asked_not_to()
    {
        var request = Draft(expirationEnabled: false);

        Assert.True(request.ExpirationEnabled);
        Assert.Equal(72, request.TokenExpirationHours);
        Assert.NotNull(request.ExpiresAtUtc);
    }

    [Fact]
    public void Expiration_cannot_be_turned_off()
    {
        var request = Draft();

        var result = request.DisableExpiration();

        Assert.True(result.IsFailure);
        Assert.Equal("Signature.Request.ExpirationRequired", result.Error.Code);
        Assert.True(request.ExpirationEnabled);
    }

    [Fact]
    public void Sending_an_old_draft_without_expiration_gives_it_the_default_lifetime()
    {
        var request = ReadyToSend();
        MakeLegacyWithoutExpiration(request);
        var sentAt = DateTime.UtcNow;

        Assert.True(request.Send(sentAt).IsSuccess);

        Assert.True(request.ExpirationEnabled);
        Assert.Equal(SignatureRequest.DefaultLinkLifetimeHours, request.TokenExpirationHours);
        Assert.Equal(sentAt.AddHours(SignatureRequest.DefaultLinkLifetimeHours), request.ExpiresAtUtc);
    }

    [Fact]
    public void An_open_link_without_expiration_gets_one_once_and_nothing_else_changes()
    {
        var request = Sent();
        MakeLegacyWithoutExpiration(request);
        var updatedAt = request.UpdatedAtUtc;
        var epoch = request.RevocationEpoch;
        var expiresAt = new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(request.AssignMissingExpiration(expiresAt));
        Assert.False(request.AssignMissingExpiration(expiresAt.AddDays(5)));

        Assert.True(request.ExpirationEnabled);
        Assert.Equal(expiresAt, request.ExpiresAtUtc);
        Assert.Equal(SignatureRequest.DefaultLinkLifetimeHours, request.TokenExpirationHours);
        Assert.Equal(updatedAt, request.UpdatedAtUtc);
        Assert.Equal(epoch, request.RevocationEpoch);
    }

    [Fact]
    public void A_request_that_already_expires_is_left_alone_by_the_backfill()
    {
        var request = Sent();
        var before = request.ExpiresAtUtc;

        Assert.False(request.AssignMissingExpiration(DateTime.UtcNow.AddDays(30)));
        Assert.Equal(before, request.ExpiresAtUtc);
    }

    [Fact]
    public void Resending_renews_the_link_for_its_lifetime_without_shortening_it()
    {
        var request = Sent(tokenHours: 240, sentAt: DateTime.UtcNow.AddHours(-230));
        var now = DateTime.UtcNow;

        Assert.True(request.RenewExpirationForResend(now).IsSuccess);
        Assert.Equal(now.AddHours(240), request.ExpiresAtUtc);

        var renewed = request.ExpiresAtUtc;
        Assert.True(request.RenewExpirationForResend(now.AddHours(-48)).IsSuccess);
        Assert.Equal(renewed, request.ExpiresAtUtc);
    }

    [Fact]
    public void The_office_default_cannot_be_never_expires()
    {
        var settings = TenantSignatureSettings.CreateForNewTenant(Guid.NewGuid(), "encrypted-secret").Value;

        var result = settings.SetExpirationEnabledByDefault(false);

        Assert.True(result.IsFailure);
        Assert.Equal("Signature.Settings.ExpirationRequired", result.Error.Code);
        Assert.True(settings.ExpirationEnabledByDefault);
    }

    [Fact]
    public void The_platform_caps_links_at_ninety_days_by_default_and_the_console_can_change_it()
    {
        var settings = SignaturePlatformSettings.Defaults();
        Assert.Equal(90, settings.MaxLinkLifetimeDays);

        Assert.True(settings.SetMaxLinkLifetimeDays(60, Guid.NewGuid(), DateTime.UtcNow).IsSuccess);
        Assert.Equal(60, settings.MaxLinkLifetimeDays);
        Assert.True(settings.SetMaxLinkLifetimeDays(0, Guid.NewGuid(), DateTime.UtcNow).IsFailure);
        Assert.True(settings.SetMaxLinkLifetimeDays(366, Guid.NewGuid(), DateTime.UtcNow).IsFailure);
    }

    [Fact]
    public void The_effective_policy_never_goes_above_the_platform_cap()
    {
        var plan = SignatureLimits.Create(10, 10, 1024 * 1024, 100, 8760, 7, false, VerificationChannel.Email);
        var policy = new EffectiveSignaturePolicy(
            plan,
            plan,
            8000,
            7,
            false,
            VerificationChannel.Email,
            RetentionYearsSource.Signature
        );

        var capped = policy.CapLinkLifetime(90 * 24);

        Assert.Equal(2160, capped.Ceilings.MaxTokenHours);
        Assert.Equal(2160, capped.ForRequests.MaxTokenHours);
        Assert.Equal(2160, capped.DefaultTokenHours);
    }

    private static SignatureRequest Draft(bool expirationEnabled = true) =>
        SignatureRequest
            .CreateDraft(
                TestSignatureLimits.Default,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Link",
                null,
                "Fiscal",
                72,
                false,
                false,
                false,
                expirationEnabled: expirationEnabled
            )
            .Value;

    private static SignatureRequest ReadyToSend(int tokenHours = 72)
    {
        var limits = TestSignatureLimits.Default;
        var request = SignatureRequest
            .CreateDraft(
                limits,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Link",
                null,
                "Fiscal",
                tokenHours,
                false,
                false,
                false
            )
            .Value;
        var document = request.AddDocument(limits, Guid.NewGuid(), "Return").Value;
        var signer = request
            .AddSigner(limits, SignerEmail.Create("s@example.test").Value, SignerFullName.Create("Signer").Value, null)
            .Value;
        Assert.True(
            request
                .PlaceField(
                    TestSignatureLimits.MaxFieldsPerSigner,
                    signer.Id,
                    document.Id,
                    SignatureFieldKind.Signature,
                    FieldPosition.Create(1, 0.1, 0.1, 0.2, 0.05).Value,
                    null,
                    true
                )
                .IsSuccess
        );
        Assert.True(
            request
                .AttachVerifiedDocument(
                    document.Id,
                    VerifiedDocument.Create(DocumentHash.Create(new string('a', 64)).Value, 5).Value
                )
                .IsSuccess
        );
        return request;
    }

    private static SignatureRequest Sent(int tokenHours = 72, DateTime? sentAt = null)
    {
        var request = ReadyToSend(tokenHours);
        Assert.True(request.Send(sentAt ?? DateTime.UtcNow).IsSuccess);
        return request;
    }

    // Una fila creada antes de D-98 con "never expires".
    private static void MakeLegacyWithoutExpiration(SignatureRequest request)
    {
        Set(request, nameof(SignatureRequest.ExpirationEnabled), false);
        Set(request, nameof(SignatureRequest.TokenExpirationHours), null);
        Set(request, nameof(SignatureRequest.ExpiresAtUtc), null);
    }

    private static void Set(SignatureRequest request, string property, object? value) =>
        typeof(SignatureRequest)
            .GetProperty(property, BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(request, value);
}
