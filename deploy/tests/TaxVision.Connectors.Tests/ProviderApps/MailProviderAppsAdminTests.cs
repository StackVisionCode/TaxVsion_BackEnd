using System.Text.Json;
using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Platform;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.TestDoubles;

namespace TaxVision.Connectors.Tests.ProviderApps;

/// <summary>Guardar, reemplazar y retirar las apps de Google y Microsoft desde la consola.</summary>
public sealed class MailProviderAppsAdminTests
{
    private const string Reason = "Moving to the new Google project";
    private static readonly MailProviderConnectionCheck Good = new(MailProviderConnectionOutcome.Succeeded);

    private readonly FakeMailProviderAppRepository _apps = new();
    private readonly FakeEncryptedSecretProtector _protector = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task First_app_is_saved_without_returning_or_recording_the_secret()
    {
        var result = await SaveAsync(Google(MailApps.GoogleId, "secret-abcd1234"));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        var app = Assert.Single(_apps.Apps);
        Assert.Equal(MailProviderAppStatus.Current, app.Status);
        Assert.Equal("secret-abcd1234", _protector.Unprotect(app.ClientSecret));

        var google = result.Value.Providers.Single(provider => provider.Code == "gmail");
        var secret = google.Fields.Single(field => field.Name == MailProviderAppFields.ClientSecret);
        Assert.Null(secret.Value);
        Assert.Equal("1234", secret.Hint);
        Assert.DoesNotContain("secret-abcd", JsonSerializer.Serialize(result.Value));

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(ConnectorsOperatorAudit.MailAppSaved, audit.Action);
        Assert.DoesNotContain("secret-abcd", JsonSerializer.Serialize(_bus.Published));
        Assert.DoesNotContain("secret-abcd", JsonSerializer.Serialize(app.DomainEvents.Cast<object>()));
    }

    [Fact]
    public async Task Rejected_credentials_are_never_saved()
    {
        Seed(MailApps.GoogleId);

        var result = await SaveAsync(
            Google(MailApps.NewGoogleId, "wrong-secret", confirmed: true),
            new MailProviderConnectionCheck(MailProviderConnectionOutcome.Rejected, MailProviderAppFields.ClientSecret)
        );

        Assert.Equal("MailProviderApp.CredentialsRejected", result.Error.Code);
        AssertUntouched();
    }

    [Fact]
    public async Task Unreachable_provider_saves_nothing()
    {
        Seed(MailApps.GoogleId);

        var result = await SaveAsync(
            Google(MailApps.GoogleId, "another-secret"),
            new MailProviderConnectionCheck(MailProviderConnectionOutcome.Unreachable)
        );

        Assert.Equal("MailProviderApp.Unreachable", result.Error.Code);
        AssertUntouched();
    }

    [Fact]
    public async Task Another_client_id_needs_confirmation()
    {
        Seed(MailApps.GoogleId);

        var result = await SaveAsync(Google(MailApps.NewGoogleId, "new-secret-1"));

        Assert.Equal("MailProviderApp.ConfirmationRequired", result.Error.Code);
        AssertUntouched();
    }

    [Fact]
    public async Task Replacing_the_app_keeps_the_previous_one_for_its_mailboxes()
    {
        Seed(MailApps.GoogleId);
        _apps.Mailboxes[(ProviderCode.Gmail, MailApps.GoogleId)] = 7;

        var result = await SaveAsync(Google(MailApps.NewGoogleId, "new-secret-1", confirmed: true));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        var previous = _apps.Apps.Single(app => app.Is(MailApps.GoogleId));
        Assert.Equal(MailProviderAppStatus.Retired, previous.Status);
        Assert.Equal("old-secret-1", _protector.Unprotect(previous.ClientSecret));
        Assert.Equal("projects/new/topics/gmail-push", previous.PushTopic);

        var google = result.Value.Providers.Single(provider => provider.Code == "gmail");
        Assert.Equal(0, google.Connections);
        Assert.Equal(7, Assert.Single(google.Retired).Connections);
        Assert.Equal(ConnectorsOperatorAudit.MailAppReplaced, OperatorStamps.SingleAudit(_bus.Published).Action);
    }

    [Fact]
    public async Task Going_back_to_a_retired_app_reactivates_it()
    {
        Seed(MailApps.GoogleId);
        await SaveAsync(Google(MailApps.NewGoogleId, "new-secret-1", confirmed: true));

        var result = await SaveAsync(
            Google(MailApps.GoogleId.ToUpperInvariant()[..4] + MailApps.GoogleId[4..], "old-secret-2", confirmed: true)
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        Assert.Equal(2, _apps.Apps.Count);
        Assert.Equal(MailApps.GoogleId, _apps.Apps.Single(app => app.Status == MailProviderAppStatus.Current).ClientId);
    }

    [Fact]
    public async Task Another_client_id_without_its_secret_is_rejected()
    {
        Seed(MailApps.GoogleId);

        var result = await SaveAsync(Google(MailApps.NewGoogleId, null, confirmed: true));

        Assert.Equal("MailProviderApp.FieldRequired", result.Error.Code);
        AssertUntouched();
    }

    [Fact]
    public async Task An_empty_secret_keeps_and_rechecks_the_saved_one()
    {
        Seed(MailApps.GoogleId);
        var tester = new FakeMailProviderAppTester(Good);
        var command = Google(MailApps.GoogleId, null);
        ((Dictionary<string, string?>)command.Values)[MailProviderAppFields.PushTopic] = "projects/x/topics/other";

        var result = await SaveAsync(command, tester);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        Assert.Equal((MailApps.GoogleId, "old-secret-1"), Assert.Single(tester.Tested));
        var app = Assert.Single(_apps.Apps);
        Assert.Equal("old-secret-1", _protector.Unprotect(app.ClientSecret));
        Assert.Equal("projects/x/topics/other", app.PushTopic);
    }

    [Fact]
    public async Task Microsoft_gets_its_own_notification_secret_and_the_common_directory()
    {
        var result = await SaveAsync(
            new SaveMailProviderAppCommand(
                ProviderCode.Graph,
                new Dictionary<string, string?>
                {
                    [MailProviderAppFields.ClientId] = MailApps.MicrosoftId,
                    [MailProviderAppFields.ClientSecret] = "microsoft-secret",
                },
                Reason,
                false,
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            )
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        var app = Assert.Single(_apps.Apps);
        Assert.Equal("common", app.DirectoryId);
        Assert.Equal(64, _protector.Unprotect(app.NotificationSecret!).Length);
    }

    [Theory]
    [InlineData(MailProviderAppFields.ClientId, "not-a-google-id")]
    [InlineData(MailProviderAppFields.PushTopic, "gmail-push")]
    [InlineData(MailProviderAppFields.PushAudience, "not a url")]
    public async Task Malformed_values_are_rejected_before_calling_the_provider(string field, string value)
    {
        var tester = new FakeMailProviderAppTester(Good);
        var command = Google(MailApps.GoogleId, "secret-abcd1234");
        ((Dictionary<string, string?>)command.Values)[field] = value;

        var result = await SaveAsync(command, tester);

        Assert.Equal("MailProviderApp.FieldInvalid", result.Error.Code);
        Assert.Empty(tester.Tested);
        Assert.Empty(_apps.Apps);
    }

    [Fact]
    public async Task Retired_app_is_removed_only_when_no_mailbox_uses_it()
    {
        Seed(MailApps.GoogleId);
        await SaveAsync(Google(MailApps.NewGoogleId, "new-secret-1", confirmed: true));
        var retired = _apps.Apps.Single(app => app.Status == MailProviderAppStatus.Retired);
        var current = _apps.Apps.Single(app => app.Status == MailProviderAppStatus.Current);
        _apps.Mailboxes[(ProviderCode.Gmail, MailApps.GoogleId)] = 1;

        Assert.Equal("MailProviderApp.IsCurrent", (await RemoveAsync(current.Id)).Error.Code);
        Assert.Equal("MailProviderApp.StillInUse", (await RemoveAsync(retired.Id)).Error.Code);
        Assert.Equal(2, _apps.Apps.Count);

        _apps.Mailboxes.Clear();
        Assert.True((await RemoveAsync(retired.Id)).IsSuccess);
        Assert.Equal(current, Assert.Single(_apps.Apps));
    }

    private static SaveMailProviderAppCommand Google(string clientId, string? secret, bool confirmed = false) =>
        new(
            ProviderCode.Gmail,
            MailApps.GoogleValues(clientId, secret),
            Reason,
            confirmed,
            OperatorStamps.OperatorId,
            OperatorStamps.Operator
        );

    private void Seed(string clientId)
    {
        var change = MailProviderApp
            .Prepare(null, ProviderCode.Gmail, MailApps.GoogleValues(clientId, "old-secret-1"))
            .Value;
        _apps.Apps.Add(MailProviderApp.Register(change, null, _protector, null, DateTime.UtcNow));
    }

    private void AssertUntouched()
    {
        var app = Assert.Single(_apps.Apps);
        Assert.Equal(MailProviderAppStatus.Current, app.Status);
        Assert.Equal(MailApps.GoogleId, app.ClientId);
        Assert.Equal("old-secret-1", _protector.Unprotect(app.ClientSecret));
        OperatorStamps.NoAudit(_bus.Published);
    }

    private Task<Result<MailProviderAppsResponse>> SaveAsync(
        SaveMailProviderAppCommand command,
        MailProviderConnectionCheck? check = null
    ) => SaveAsync(command, new FakeMailProviderAppTester(check ?? Good));

    private Task<Result<MailProviderAppsResponse>> SaveAsync(
        SaveMailProviderAppCommand command,
        FakeMailProviderAppTester tester
    ) =>
        SaveMailProviderAppHandler.Handle(
            command,
            _apps,
            _protector,
            tester,
            new FakeMailProviderUrls(),
            _unitOfWork,
            new HandlerTransactionUnit(_unitOfWork, _bus),
            TimeProvider.System,
            CancellationToken.None
        );

    private Task<Result<MailProviderAppsResponse>> RemoveAsync(Guid id) =>
        RemoveRetiredMailAppHandler.Handle(
            new RemoveRetiredMailAppCommand(id, Reason, OperatorStamps.OperatorId, OperatorStamps.Operator),
            _apps,
            new FakeMailProviderUrls(),
            _unitOfWork,
            _bus,
            CancellationToken.None
        );
}
