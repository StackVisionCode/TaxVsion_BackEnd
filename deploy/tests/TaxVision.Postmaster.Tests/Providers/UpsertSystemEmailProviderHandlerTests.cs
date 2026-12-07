using TaxVision.Postmaster.Application.Providers.Commands.UpsertSystemEmailProvider;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Tests.Consumers;

namespace TaxVision.Postmaster.Tests.Providers;

public sealed class UpsertSystemEmailProviderHandlerTests
{
    private static UpsertSystemEmailProviderCommand CreateCommand(string providerCode = "smtp-default") =>
        new(
            providerCode,
            "Corporate SMTP",
            EmailProviderType.Smtp,
            "no-reply@taxvision.com",
            "TaxVision",
            "smtp.sendgrid.net",
            587,
            true,
            "apikey",
            "real-secret",
            120,
            Reason: Reason
        );

    private const string Reason = "Rotating the SMTP relay after the vendor change.";

    [Fact]
    public async Task Handle_creates_provider_when_none_exists_for_code()
    {
        var repository = new FakeSystemEmailProviderRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await UpsertSystemEmailProviderHandler.Handle(
            CreateCommand(),
            repository,
            new FakeSecretProtector(),
            new FakeActivityApiKeyTester(),
            unitOfWork,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var stored = await repository.GetByCodeAsync("smtp-default", CancellationToken.None);
        Assert.True(stored.IsSuccess);
        Assert.Equal("smtp.sendgrid.net", stored.Value.Host);
        Assert.Equal("real-secret", stored.Value.PasswordCipher!.Cipher);
    }

    [Fact]
    public async Task Handle_reconfigures_existing_provider_instead_of_duplicating()
    {
        var repository = new FakeSystemEmailProviderRepository();
        var unitOfWork = new FakeUnitOfWork();
        await UpsertSystemEmailProviderHandler.Handle(
            CreateCommand(),
            repository,
            new FakeSecretProtector(),
            new FakeActivityApiKeyTester(),
            unitOfWork,
            new FakeMessageBus(),
            CancellationToken.None
        );

        var updateCommand = CreateCommand() with { Host = "smtp2.sendgrid.net", RateLimitPerMinute = 300 };
        var result = await UpsertSystemEmailProviderHandler.Handle(
            updateCommand,
            repository,
            new FakeSecretProtector(),
            new FakeActivityApiKeyTester(),
            unitOfWork,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var stored = await repository.GetByCodeAsync("smtp-default", CancellationToken.None);
        Assert.Equal("smtp2.sendgrid.net", stored.Value.Host);
        Assert.Equal(300, stored.Value.RateLimitPerMinute);
    }

    [Fact]
    public async Task Handle_fails_when_smtp_host_missing_for_new_provider()
    {
        var repository = new FakeSystemEmailProviderRepository();
        var command = CreateCommand() with { Host = null };

        var result = await UpsertSystemEmailProviderHandler.Handle(
            command,
            repository,
            new FakeSecretProtector(),
            new FakeActivityApiKeyTester(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("SystemEmailProvider.Host", result.Error.Code);
    }

    [Fact]
    public async Task Omitted_username_and_password_keep_the_stored_credentials()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(
            CreateCommand() with
            {
                Host = "SMTP.sendgrid.net",
                Port = 2525,
                Username = null,
                Password = null,
            },
            repository
        );

        Assert.True(result.IsSuccess);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Equal(2525, stored.Port);
        Assert.Equal("apikey", stored.Username);
        Assert.Equal("real-secret", stored.PasswordCipher!.Cipher);
    }

    [Fact]
    public async Task Another_host_needs_the_password_again()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(CreateCommand() with { Host = "smtp.example.com", Password = null }, repository);

        Assert.Equal("SystemEmailProvider.PasswordRequired", result.Error.Code);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Equal("smtp.sendgrid.net", stored.Host);
    }

    [Fact]
    public async Task Another_host_is_accepted_when_the_credentials_are_cleared()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(
            CreateCommand() with
            {
                Host = "smtp.example.com",
                Username = null,
                Password = null,
                ClearCredentials = true,
            },
            repository
        );

        Assert.True(result.IsSuccess);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Equal("smtp.example.com", stored.Host);
        Assert.Null(stored.PasswordCipher);
    }

    [Fact]
    public async Task Blank_password_keeps_the_stored_one()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(CreateCommand() with { Password = "  " }, repository);

        Assert.True(result.IsSuccess);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Equal("real-secret", stored.PasswordCipher!.Cipher);
    }

    [Fact]
    public async Task Credentials_are_cleared_only_when_asked()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(
            CreateCommand() with
            {
                Username = null,
                Password = null,
                ClearCredentials = true,
            },
            repository
        );

        Assert.True(result.IsSuccess);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Null(stored.Username);
        Assert.Null(stored.PasswordCipher);
    }

    [Fact]
    public async Task Clearing_and_sending_a_new_password_together_is_rejected()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(CreateCommand() with { ClearCredentials = true }, repository);

        Assert.True(result.IsFailure);
        Assert.Equal("SystemEmailProvider.CredentialsConflict", result.Error.Code);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Equal("real-secret", stored.PasswordCipher!.Cipher);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    public async Task Requires_a_reason(string? reason)
    {
        var repository = new FakeSystemEmailProviderRepository();

        var result = await HandleAsync(CreateCommand() with { Reason = reason }, repository);

        Assert.True(result.IsFailure);
        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.True((await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).IsFailure);
    }

    [Fact]
    public async Task The_display_name_of_an_existing_provider_can_be_renamed()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(CreateCommand() with { DisplayName = "  Relay B  " }, repository);

        Assert.True(result.IsSuccess);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Equal("Relay B", stored.DisplayName);
    }

    [Fact]
    public async Task A_blank_display_name_does_not_rename_the_provider()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(CreateCommand() with { DisplayName = " " }, repository);

        Assert.Equal("SystemEmailProvider.DisplayName", result.Error.Code);
        Assert.Equal(
            "Corporate SMTP",
            (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value.DisplayName
        );
    }

    [Fact]
    public async Task The_provider_type_of_an_existing_provider_cannot_change()
    {
        var repository = new FakeSystemEmailProviderRepository();
        await HandleAsync(CreateCommand(), repository);

        var result = await HandleAsync(
            CreateCommand() with
            {
                ProviderType = EmailProviderType.GraphSend,
                Host = "smtp2.sendgrid.net",
            },
            repository
        );

        Assert.Equal("SystemEmailProvider.ProviderTypeImmutable", result.Error.Code);
        var stored = (await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).Value;
        Assert.Equal(EmailProviderType.Smtp, stored.ProviderType);
        Assert.Equal("smtp.sendgrid.net", stored.Host);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("169.254.169.254")]
    [InlineData("metadata.google.internal")]
    [InlineData("rabbitmq")]
    [InlineData("[::1]")]
    public async Task An_internal_smtp_host_is_rejected(string host)
    {
        var repository = new FakeSystemEmailProviderRepository();

        var result = await HandleAsync(CreateCommand() with { Host = host }, repository);

        Assert.Equal("SystemEmailProvider.HostNotAllowed", result.Error.Code);
        Assert.True((await repository.GetByCodeAsync("smtp-default", CancellationToken.None)).IsFailure);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    public async Task A_port_out_of_range_is_rejected(int port)
    {
        var result = await HandleAsync(CreateCommand() with { Port = port }, new FakeSystemEmailProviderRepository());

        Assert.Equal("SystemEmailProvider.Port", result.Error.Code);
    }

    private static Task<BuildingBlocks.Results.Result> HandleAsync(
        UpsertSystemEmailProviderCommand command,
        FakeSystemEmailProviderRepository repository
    ) =>
        UpsertSystemEmailProviderHandler.Handle(
            command,
            repository,
            new FakeSecretProtector(),
            new FakeActivityApiKeyTester(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );
}
