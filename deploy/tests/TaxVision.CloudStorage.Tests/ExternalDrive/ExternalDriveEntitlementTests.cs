using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// <c>feature.external_drive</c>: sin el derecho no se inicia OAuth ni se completa el callback (no se canjea el
/// código ni se guarda nada). Ausente en la foto = valor de plataforma (True): nadie pierde nada al desplegar.
/// </summary>
public sealed class ExternalDriveEntitlementTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public void An_absent_key_takes_the_platform_value()
    {
        var verdict = ExternalDriveEntitlement.Evaluate(new Dictionary<string, string>(), true, "Active");

        Assert.True(verdict.Entitled);
        Assert.Null(verdict.DenialReason);
    }

    [Fact]
    public void A_false_key_denies_with_entitlement_lost()
    {
        var verdict = ExternalDriveEntitlement.Evaluate(
            new Dictionary<string, string> { [ExternalDriveEntitlement.FeatureKey] = "False" },
            true,
            "Active"
        );

        Assert.False(verdict.Entitled);
        Assert.Equal(CloudConnectionStateReason.EntitlementLost, verdict.DenialReason);
    }

    [Theory]
    [InlineData(false, "Active")]
    [InlineData(null, "Suspended")]
    public void A_subscription_without_access_denies_with_subscription_suspended(bool? grantsAccess, string status)
    {
        var verdict = ExternalDriveEntitlement.Evaluate(
            new Dictionary<string, string> { [ExternalDriveEntitlement.FeatureKey] = "True" },
            grantsAccess,
            status
        );

        Assert.False(verdict.Entitled);
        Assert.Equal(CloudConnectionStateReason.SubscriptionSuspended, verdict.DenialReason);
    }

    [Fact]
    public async Task Without_a_local_projection_the_office_keeps_the_platform_value()
    {
        await using var db = ExternalDriveTestKit.NewDb();

        Assert.True(await ExternalDriveTestKit.Entitlement(db).IsEntitledAsync(Tenant, CancellationToken.None));
    }

    [Theory]
    [InlineData(CloudProviderIds.GoogleDrive)]
    [InlineData(CloudProviderIds.OneDrive)]
    [InlineData(CloudProviderIds.Dropbox)]
    public async Task Starting_oauth_without_the_feature_fails_and_creates_no_state(string provider)
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await ExternalDriveTestKit.DenyAsync(db, Tenant);
        await using var services = ExternalDriveTestKit.Services(db, new ScriptedHttpHandler());

        var result = await Start(services, provider);

        Assert.Equal("Entitlement.FeatureUnavailable", result.Error.Code);
        Assert.Empty(await db.CloudProviderOAuthStates.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Starting_oauth_with_the_feature_returns_the_authorization_url()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await using var services = ExternalDriveTestKit.Services(db, new ScriptedHttpHandler());

        var result = await Start(services, CloudProviderIds.Dropbox);

        Assert.True(result.IsSuccess);
        Assert.Single(await db.CloudProviderOAuthStates.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_callback_after_losing_the_feature_exchanges_nothing_and_saves_nothing()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var http = new ScriptedHttpHandler();
        await using var services = ExternalDriveTestKit.Services(db, http);
        var started = await Start(services, CloudProviderIds.GoogleDrive);
        var stateId = (await db.CloudProviderOAuthStates.IgnoreQueryFilters().SingleAsync()).Id;
        await ExternalDriveTestKit.DenyAsync(db, Tenant);

        var result = await ActivatorUtilities
            .CreateInstance<GoogleDriveConnectionService>(services)
            .CompleteAsync(stateId, "code", CancellationToken.None);

        Assert.True(started.IsSuccess);
        Assert.Equal("Entitlement.FeatureUnavailable", result.Error.Code);
        Assert.Empty(http.Sent);
        Assert.Empty(await db.CloudConnections.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await db.CloudProviderOAuthStates.IgnoreQueryFilters().ToListAsync());
    }

    private static Task<BuildingBlocks.Results.Result<string>> Start(IServiceProvider services, string provider) =>
        provider switch
        {
            CloudProviderIds.GoogleDrive => ActivatorUtilities
                .CreateInstance<GoogleDriveConnectionService>(services)
                .StartAsync(Tenant, Guid.NewGuid(), null, CancellationToken.None),
            CloudProviderIds.OneDrive => ActivatorUtilities
                .CreateInstance<OneDriveConnectionService>(services)
                .StartAsync(Tenant, Guid.NewGuid(), null, CancellationToken.None),
            _ => ActivatorUtilities
                .CreateInstance<DropboxConnectionService>(services)
                .StartAsync(Tenant, Guid.NewGuid(), null, CancellationToken.None),
        };
}
