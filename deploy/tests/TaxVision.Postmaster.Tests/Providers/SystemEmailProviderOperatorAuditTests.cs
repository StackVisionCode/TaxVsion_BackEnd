using TaxVision.Postmaster.Application.Platform;
using TaxVision.Postmaster.Application.Providers.Commands.UpsertSystemEmailProvider;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Tests.Consumers;
using TaxVision.Postmaster.Tests.TestDoubles;

namespace TaxVision.Postmaster.Tests.Providers;

/// <summary>
/// V2-F2-L09: configurar el proveedor de correo del sistema deja un registro de operador. El antes/después nunca lleva
/// la contraseña, el usuario SMTP ni el remitente: solo si las credenciales cambiaron.
/// </summary>
public sealed class SystemEmailProviderOperatorAuditTests
{
    private const string Secret = "super-secret-api-key-value";
    private const string SmtpUser = "smtp-user-should-not-travel";
    private const string Reason = "Rotating the SMTP relay after the vendor change.";

    private static UpsertSystemEmailProviderCommand Command(bool stamped = true) =>
        new(
            "smtp-default",
            "Corporate SMTP",
            EmailProviderType.Smtp,
            "no-reply@taxoffix.io",
            "TaxOffix",
            "smtp.sendgrid.net",
            587,
            true,
            SmtpUser,
            Secret,
            120,
            Reason: Reason,
            Operator: stamped ? OperatorStamps.Operator : null
        );

    [Fact]
    public async Task Creating_the_system_provider_is_recorded_without_secrets()
    {
        var bus = new FakeMessageBus();

        var result = await HandleAsync(Command(), new FakeSystemEmailProviderRepository(), bus);

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PostmasterOperatorAudit.SystemProviderConfigured, record.Action);
        Assert.Equal(PostmasterOperatorAudit.SystemProviderResource, record.ResourceType);
        Assert.Equal("smtp-default", record.ResourceId);
        Assert.Null(record.BeforeJson);
        Assert.Contains("\"credentialsChanged\":true", record.AfterJson);
        AssertNoSecrets(record.AfterJson);
    }

    [Fact]
    public async Task Reconfiguring_the_system_provider_records_before_and_after_without_secrets()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(Command(stamped: false), repository, new FakeMessageBus());
        var bus = new FakeMessageBus();

        var result = await HandleAsync(
            Command() with
            {
                Host = "smtp2.sendgrid.net",
                Password = "another-secret-value",
            },
            repository,
            bus
        );

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Contains("smtp.sendgrid.net", record.BeforeJson);
        Assert.Contains("smtp2.sendgrid.net", record.AfterJson);
        Assert.Contains("\"credentialsChanged\":true", record.AfterJson);
        AssertNoSecrets(record.BeforeJson);
        AssertNoSecrets(record.AfterJson);
        Assert.DoesNotContain("another-secret-value", record.AfterJson);
    }

    [Fact]
    public async Task Reason_travels_and_kept_credentials_are_not_a_change()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(Command(stamped: false), repository, new FakeMessageBus());
        var bus = new FakeMessageBus();

        var result = await HandleAsync(Command() with { Username = null, Password = null }, repository, bus);

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(Reason, record.Reason);
        Assert.Contains("\"credentialsConfigured\":true", record.AfterJson);
        Assert.Contains("\"credentialsChanged\":false", record.AfterJson);
        AssertNoSecrets(record.AfterJson);
    }

    [Fact]
    public async Task Clearing_credentials_is_recorded_without_secrets()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(Command(stamped: false), repository, new FakeMessageBus());
        var bus = new FakeMessageBus();

        var result = await HandleAsync(
            Command() with
            {
                Username = null,
                Password = null,
                ClearCredentials = true,
            },
            repository,
            bus
        );

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Contains("\"credentialsCleared\":true", record.AfterJson);
        Assert.Contains("\"credentialsConfigured\":false", record.AfterJson);
        AssertNoSecrets(record.BeforeJson);
        AssertNoSecrets(record.AfterJson);
    }

    [Fact]
    public async Task Without_stamp_nothing_is_recorded()
    {
        var bus = new FakeMessageBus();

        var result = await HandleAsync(Command(stamped: false), new FakeSystemEmailProviderRepository(), bus);

        Assert.True(result.IsSuccess);
        OperatorStamps.NoAudit(bus.Published);
    }

    private static void AssertNoSecrets(string? json)
    {
        Assert.NotNull(json);
        Assert.DoesNotContain(Secret, json);
        Assert.DoesNotContain(SmtpUser, json);
        Assert.DoesNotContain("no-reply@taxoffix.io", json);
    }

    private static Task<BuildingBlocks.Results.Result> HandleAsync(
        UpsertSystemEmailProviderCommand command,
        FakeSystemEmailProviderRepository repository,
        FakeMessageBus bus
    ) =>
        UpsertSystemEmailProviderHandler.Handle(
            command,
            repository,
            new FakeSecretProtector(),
            new FakeActivityApiKeyTester(),
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );
}
