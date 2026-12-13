using System.Text.Json;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Tests.Application;
using TaxVision.CloudStorage.Tests.TestDoubles;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Guardar, reemplazar y retirar las apps de Google Drive, OneDrive y Dropbox desde la consola.</summary>
public sealed class DriveProviderAppsAdminTests
{
    private const string Reason = "Moving to the new Dropbox app";
    private const string OldKey = "oldappkey123456";
    private const string NewKey = "newappkey123456";
    private static readonly DriveProviderConnectionCheck Good = new(DriveProviderConnectionOutcome.Succeeded);

    private readonly FakeDriveProviderAppRepository _apps = new();
    private readonly AesGcmSecretProtector _protector = new(new byte[32]);
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task First_app_is_saved_without_returning_or_recording_the_secret()
    {
        var result = await SaveAsync(Dropbox(OldKey, "secret-abcd1234"));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        var app = Assert.Single(_apps.Apps);
        Assert.Equal(DriveProviderAppStatus.Current, app.Status);
        Assert.Equal("secret-abcd1234", SecretOf(app));
        Assert.DoesNotContain("secret-abcd", app.ProtectedClientSecret);

        var dropbox = Of(result);
        var secret = dropbox.Fields.Single(field => field.Name == DriveProviderAppFields.ClientSecret);
        Assert.Null(secret.Value);
        Assert.Equal("1234", secret.Hint);
        Assert.DoesNotContain("secret-abcd", JsonSerializer.Serialize(result.Value));

        Assert.Equal(CloudStorageOperatorAudit.DriveAppSaved, OperatorStamps.SingleAudit(_bus.Published).Action);
        Assert.DoesNotContain("secret-abcd", JsonSerializer.Serialize(_bus.Published));
        Assert.DoesNotContain("secret-abcd", JsonSerializer.Serialize(app.DomainEvents.Cast<object>()));
    }

    [Theory]
    [InlineData(DriveProviderConnectionOutcome.Rejected, "DriveProviderApp.CredentialsRejected")]
    [InlineData(DriveProviderConnectionOutcome.Unreachable, "DriveProviderApp.Unreachable")]
    public async Task An_app_the_provider_does_not_confirm_is_never_saved(
        DriveProviderConnectionOutcome outcome,
        string error
    )
    {
        Seed(OldKey);

        var result = await SaveAsync(
            Dropbox(NewKey, "wrong-secret", confirmed: true),
            new DriveProviderConnectionCheck(outcome)
        );

        Assert.Equal(error, result.Error.Code);
        AssertUntouched();
    }

    [Fact]
    public async Task Another_client_id_needs_confirmation_and_its_own_secret()
    {
        Seed(OldKey);

        Assert.Equal(
            "DriveProviderApp.ConfirmationRequired",
            (await SaveAsync(Dropbox(NewKey, "new-secret-1"))).Error.Code
        );
        Assert.Equal(
            "DriveProviderApp.FieldRequired",
            (await SaveAsync(Dropbox(NewKey, null, confirmed: true))).Error.Code
        );
        AssertUntouched();
    }

    [Fact]
    public async Task Replacing_the_app_keeps_the_previous_one_for_its_drives()
    {
        Seed(OldKey);
        _apps.Drives[(CloudProviderIds.Dropbox, OldKey)] = 4;

        var result = await SaveAsync(Dropbox(NewKey, "new-secret-1", confirmed: true));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        var previous = _apps.Apps.Single(app => app.Is(OldKey));
        Assert.Equal(DriveProviderAppStatus.Retired, previous.Status);
        Assert.Equal("old-secret-1", SecretOf(previous));
        Assert.Equal(0, Of(result).Connections);
        Assert.Equal(4, Assert.Single(Of(result).Retired).Connections);
        Assert.Equal(CloudStorageOperatorAudit.DriveAppReplaced, OperatorStamps.SingleAudit(_bus.Published).Action);
    }

    [Fact]
    public async Task A_new_secret_for_the_same_app_only_changes_the_secret()
    {
        Seed(OldKey);

        var result = await SaveAsync(Dropbox(OldKey, "rotated-secret"));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        var app = Assert.Single(_apps.Apps);
        Assert.Equal("rotated-secret", SecretOf(app));
        Assert.Equal(DriveProviderAppStatus.Current, app.Status);
    }

    [Fact]
    public async Task Going_back_to_a_retired_app_reactivates_it()
    {
        Seed(OldKey);
        await SaveAsync(Dropbox(NewKey, "new-secret-1", confirmed: true));

        var result = await SaveAsync(Dropbox(OldKey, "old-secret-2", confirmed: true));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        Assert.Equal(2, _apps.Apps.Count);
        Assert.Equal(OldKey, _apps.Apps.Single(app => app.Status == DriveProviderAppStatus.Current).ClientId);
    }

    [Theory]
    [InlineData(CloudProviderIds.GoogleDrive, "not-a-google-id")]
    [InlineData(CloudProviderIds.OneDrive, "not-a-guid")]
    [InlineData(CloudProviderIds.Dropbox, "has spaces here")]
    public async Task Malformed_client_ids_are_rejected_before_calling_the_provider(string provider, string clientId)
    {
        var tester = new FakeDriveProviderAppTester(Good);

        var result = await SaveAsync(Dropbox(clientId, "secret-abcd1234") with { Provider = provider }, tester);

        Assert.Equal("DriveProviderApp.FieldInvalid", result.Error.Code);
        Assert.Empty(tester.Tested);
        Assert.Empty(_apps.Apps);
    }

    [Fact]
    public async Task Retired_app_is_removed_only_when_no_drive_uses_it()
    {
        Seed(OldKey);
        await SaveAsync(Dropbox(NewKey, "new-secret-1", confirmed: true));
        var retired = _apps.Apps.Single(app => app.Status == DriveProviderAppStatus.Retired);
        var current = _apps.Apps.Single(app => app.Status == DriveProviderAppStatus.Current);
        _apps.Drives[(CloudProviderIds.Dropbox, OldKey)] = 1;

        Assert.Equal("DriveProviderApp.IsCurrent", (await RemoveAsync(current.Id)).Error.Code);
        Assert.Equal("DriveProviderApp.StillInUse", (await RemoveAsync(retired.Id)).Error.Code);
        Assert.Equal(2, _apps.Apps.Count);

        _apps.Drives.Clear();
        Assert.True((await RemoveAsync(retired.Id)).IsSuccess);
        Assert.Equal(current, Assert.Single(_apps.Apps));
    }

    private static DriveProviderAppResponse Of(Result<DriveProviderAppsResponse> result) =>
        result.Value.Providers.Single(provider => provider.Code == CloudProviderIds.Dropbox);

    private static SaveDriveProviderAppCommand Dropbox(string clientId, string? secret, bool confirmed = false) =>
        new(
            CloudProviderIds.Dropbox,
            DriveApps.Values(clientId, secret),
            Reason,
            confirmed,
            OperatorStamps.OperatorId,
            OperatorStamps.Operator
        );

    private void Seed(string clientId) =>
        _apps.Apps.Add(DriveApps.New(CloudProviderIds.Dropbox, clientId, "old-secret-1", _protector));

    private string SecretOf(DriveProviderApp app)
    {
        Assert.True(_protector.TryUnprotect(app.ProtectedClientSecret, out var secret, out _));
        return secret;
    }

    private void AssertUntouched()
    {
        var app = Assert.Single(_apps.Apps);
        Assert.Equal(DriveProviderAppStatus.Current, app.Status);
        Assert.Equal(OldKey, app.ClientId);
        Assert.Equal("old-secret-1", SecretOf(app));
        OperatorStamps.NoAudit(_bus.Published);
    }

    private Task<Result<DriveProviderAppsResponse>> SaveAsync(
        SaveDriveProviderAppCommand command,
        DriveProviderConnectionCheck? check = null
    ) => SaveAsync(command, new FakeDriveProviderAppTester(check ?? Good));

    private Task<Result<DriveProviderAppsResponse>> SaveAsync(
        SaveDriveProviderAppCommand command,
        FakeDriveProviderAppTester tester
    ) =>
        SaveDriveProviderAppHandler.Handle(
            command,
            _apps,
            _protector,
            tester,
            new FakeDriveProviderUrls(),
            _unitOfWork,
            _bus,
            new FakeSystemClock(DateTime.UtcNow),
            CancellationToken.None
        );

    private Task<Result<DriveProviderAppsResponse>> RemoveAsync(Guid id) =>
        RemoveRetiredDriveAppHandler.Handle(
            new RemoveRetiredDriveAppCommand(id, Reason, OperatorStamps.OperatorId, OperatorStamps.Operator),
            _apps,
            new FakeDriveProviderUrls(),
            _unitOfWork,
            _bus,
            CancellationToken.None
        );
}
