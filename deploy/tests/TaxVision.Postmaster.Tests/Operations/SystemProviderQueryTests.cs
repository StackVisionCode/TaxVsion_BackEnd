using System.Text.Json;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Infrastructure.Persistence.Operations;

namespace TaxVision.Postmaster.Tests.Operations;

/// <summary>V2-F8-L06 (NEW-PMS-01): la consola ve el proveedor de correo del sistema, nunca su secreto ni su usuario.</summary>
public sealed class SystemProviderQueryTests
{
    private const string Cipher = "CfDJ8-cipher-of-the-smtp-password";
    private const string SmtpUser = "smtp-user-should-not-travel";

    [Fact]
    public async Task Never_returns_secret()
    {
        await using var db = OperationsTestData.NewDb();
        var provider = SystemEmailProvider
            .Create(
                "smtp-default",
                "Corporate SMTP",
                EmailProviderType.Smtp,
                "no-reply@taxoffix.io",
                "TaxOffix",
                "smtp.sendgrid.net",
                587,
                true,
                SmtpUser,
                Cipher,
                120,
                OperationsTestData.Now
            )
            .Value;
        await db.SystemEmailProviders.AddAsync(provider);
        await db.SaveChangesAsync();

        var providers = await ListSystemEmailProvidersHandler.Handle(
            new ListSystemEmailProvidersQuery(),
            new PostmasterOperationsReader(db),
            CancellationToken.None
        );

        var view = Assert.Single(providers);
        Assert.Equal("smtp-default", view.ProviderCode);
        Assert.Equal("smtp.sendgrid.net", view.Host);
        Assert.True(view.CredentialsConfigured);

        var json = JsonSerializer.Serialize(providers);
        Assert.DoesNotContain(Cipher, json);
        Assert.DoesNotContain(SmtpUser, json);
        Assert.DoesNotContain(
            typeof(SystemEmailProviderView).GetProperties(),
            p =>
                new[] { "password", "secret", "cipher", "username", "apikey", "token" }.Any(word =>
                    p.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
                )
        );
    }

    [Fact]
    public async Task Single_provider_reports_has_password_and_masked_username()
    {
        await using var db = OperationsTestData.NewDb();
        await db.SystemEmailProviders.AddAsync(Provider("smtp-default", "relay-user@taxoffix.io", Cipher));
        await db.SystemEmailProviders.AddAsync(Provider("smtp-backup", null, null));
        await db.SaveChangesAsync();
        var reader = new PostmasterOperationsReader(db);

        var configured = await GetSystemEmailProviderHandler.Handle(
            new GetSystemEmailProviderQuery("smtp-default"),
            reader,
            CancellationToken.None
        );
        var empty = await GetSystemEmailProviderHandler.Handle(
            new GetSystemEmailProviderQuery("smtp-backup"),
            reader,
            CancellationToken.None
        );
        var missing = await GetSystemEmailProviderHandler.Handle(
            new GetSystemEmailProviderQuery("nope"),
            reader,
            CancellationToken.None
        );

        Assert.True(configured.Value.HasPassword);
        Assert.Equal("r***@taxoffix.io", configured.Value.MaskedUsername);
        Assert.Equal("smtp.sendgrid.net", configured.Value.Host);
        Assert.False(empty.Value.HasPassword);
        Assert.Null(empty.Value.MaskedUsername);
        Assert.Equal("SystemEmailProvider.NotFound", missing.Error.Code);
        var json = JsonSerializer.Serialize(configured.Value);
        Assert.DoesNotContain(Cipher, json);
        Assert.DoesNotContain("relay-user", json);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("apikey", "a***y")]
    [InlineData("ab", "***")]
    [InlineData("relay-user@taxoffix.io", "r***@taxoffix.io")]
    public void Username_is_masked(string? username, string? expected) =>
        Assert.Equal(expected, SmtpUsernameMask.Mask(username));

    private static SystemEmailProvider Provider(string code, string? username, string? cipher) =>
        SystemEmailProvider
            .Create(
                code,
                "Corporate SMTP",
                EmailProviderType.Smtp,
                "no-reply@taxoffix.io",
                "TaxOffix",
                "smtp.sendgrid.net",
                587,
                true,
                username,
                cipher,
                120,
                OperationsTestData.Now
            )
            .Value;
}
