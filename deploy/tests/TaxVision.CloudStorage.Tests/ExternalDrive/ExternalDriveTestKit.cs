using BuildingBlocks.Results;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Base en memoria y dobles comunes de las pruebas de External Drive.</summary>
internal static class ExternalDriveTestKit
{
    public static CloudStorageDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenant()
        );

    public static ExternalDriveEntitlement Entitlement(CloudStorageDbContext db) =>
        new(new TenantCloudConnectionRepository(db));

    /// <summary>La oficina perdió External Drive (proyección local con el derecho en falso).</summary>
    public static async Task DenyAsync(
        CloudStorageDbContext db,
        Guid tenantId,
        CloudConnectionStateReason reason = CloudConnectionStateReason.EntitlementLost
    )
    {
        db.ExternalDriveAccesses.Add(TenantExternalDriveAccess.Create(tenantId, 1, false, reason, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    public static async Task<TenantCloudConnection> ConnectAsync(
        CloudStorageDbContext db,
        Guid tenantId,
        string provider = CloudProviderIds.GoogleDrive
    )
    {
        var connection = TenantCloudConnection.Connect(tenantId, provider, "office@firm.com", "refresh-token");
        db.CloudConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection;
    }

    /// <summary>Todo lo que usan los servicios de conexión y los espejos, sobre la base dada y HTTP guionizado.</summary>
    public static ServiceProvider Services(
        CloudStorageDbContext db,
        ScriptedHttpHandler http,
        FakeTokenRevoker? revoker = null,
        FakeDriveProviderApps? apps = null
    ) =>
        new ServiceCollection()
            .AddSingleton(db)
            .AddSingleton<IHttpClientFactory>(new HandlerClients(http))
            .AddSingleton<ISecretProtector, PlainSecretProtector>()
            .AddSingleton<ICloudProviderTokenRevoker>(revoker ?? new FakeTokenRevoker())
            .AddSingleton<ITenantCloudConnectionRepository, TenantCloudConnectionRepository>()
            .AddSingleton<ExternalDriveEntitlement>()
            .AddSingleton<CloudConnectionLifecycle>()
            .AddSingleton<CloudProviderOAuthStateStore>()
            .AddSingleton<CloudConnectionCompletion>()
            .AddSingleton<CloudConnectionDisconnector>()
            .AddSingleton<IDriveProviderApps>(apps ?? new FakeDriveProviderApps())
            .AddSingleton(Options.Create(Configured(new GoogleDriveOptions())))
            .AddSingleton(Options.Create(Configured(new OneDriveOptions())))
            .AddSingleton(Options.Create(Configured(new DropboxOptions())))
            .BuildServiceProvider();

    private static T Configured<T>(T options)
        where T : class
    {
        typeof(T).GetProperty("RedirectUri")!.SetValue(options, "https://api.taxoffix.test/callback");
        typeof(T).GetProperty("FrontendReturnUri")!.SetValue(options, "https://crm.taxoffix.test/storage");
        return options;
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => throw new InvalidOperationException();
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }

    private sealed class HandlerClients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class PlainSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public bool TryUnprotect(string? protectedValue, out string plaintext, out SecretUnprotectFailure failure)
        {
            plaintext = protectedValue ?? string.Empty;
            failure = default;
            return true;
        }
    }
}

/// <summary>Revocación en el proveedor guionizada; guarda a quién se pidió.</summary>
internal sealed class FakeTokenRevoker(CloudProviderRevocationOutcome outcome = CloudProviderRevocationOutcome.Revoked)
    : ICloudProviderTokenRevoker
{
    public List<string> Calls { get; } = [];

    public Task<CloudProviderRevocationOutcome> RevokeAsync(
        string provider,
        string protectedRefreshToken,
        string? clientId,
        CancellationToken ct
    )
    {
        Calls.Add(provider);
        return Task.FromResult(outcome);
    }
}

/// <summary>Apps de los proveedores en memoria: la primera es la más antigua y la última, la vigente.</summary>
internal sealed class FakeDriveProviderApps(params string[] clientIds) : IDriveProviderApps
{
    private readonly string[] _clientIds = clientIds.Length == 0 ? ["id"] : clientIds;

    /// <summary>Simula base o llave caídas.</summary>
    public bool Unavailable { get; init; }

    public Result<DriveAppCredentials> Current(string provider) =>
        Result.Success(new DriveAppCredentials(provider, _clientIds[^1], $"secret-of-{_clientIds[^1]}", true));

    public Task<Result<DriveAppCredentials>> FindAsync(string provider, string? clientId, CancellationToken ct)
    {
        var id = clientId ?? _clientIds[0];
        return Task.FromResult(
            Unavailable || !_clientIds.Contains(id)
                ? Result.Failure<DriveAppCredentials>(DriveProviderAppLookupErrors.Unavailable)
                : Result.Success(new DriveAppCredentials(provider, id, $"secret-of-{id}", id == _clientIds[^1]))
        );
    }
}

/// <summary>Guarda de verdad en la base en memoria.</summary>
internal sealed class DbUnitOfWork(CloudStorageDbContext db) : BuildingBlocks.Persistence.IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}

internal sealed class NoOpCorrelation : BuildingBlocks.Common.ICorrelationContext
{
    public string CorrelationId { get; private set; } = string.Empty;

    public void Set(string correlationId) => CorrelationId = correlationId;

    public IDisposable Push(string correlationId)
    {
        CorrelationId = correlationId;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() { }
    }
}
