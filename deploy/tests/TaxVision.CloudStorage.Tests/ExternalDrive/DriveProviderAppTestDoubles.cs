using BuildingBlocks.Security;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

internal static class DriveApps
{
    public static Dictionary<string, string?> Values(string clientId, string? secret) =>
        new() { [DriveProviderAppFields.ClientId] = clientId, [DriveProviderAppFields.ClientSecret] = secret };

    public static DriveProviderApp New(string provider, string clientId, string secret, ISecretProtector protector) =>
        DriveProviderApp.Register(
            DriveProviderApp.Prepare(null, provider, Values(clientId, secret)).Value,
            protector,
            null,
            DateTime.UtcNow
        );
}

internal sealed class FakeDriveProviderAppRepository : IDriveProviderAppRepository
{
    public List<DriveProviderApp> Apps { get; } = [];
    public Dictionary<(string, string), int> Drives { get; } = [];
    public bool Fails { get; set; }

    public Task<IReadOnlyList<DriveProviderApp>> ListAsync(CancellationToken ct) =>
        Fails
            ? throw new InvalidOperationException("database down")
            : Task.FromResult<IReadOnlyList<DriveProviderApp>>(Apps.ToList());

    public Task<DriveProviderApp?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Apps.Find(app => app.Id == id));

    public void Add(DriveProviderApp app) => Apps.Add(app);

    public void Remove(DriveProviderApp app) => Apps.Remove(app);

    public Task<IReadOnlyDictionary<(string Provider, string ClientId), int>> CountDrivesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<(string Provider, string ClientId), int>>(Drives);

    public Task<int> TagUntaggedConnectionsAsync(string provider, string clientId, CancellationToken ct) =>
        Task.FromResult(0);
}

internal sealed class FakeDriveProviderAppTester(DriveProviderConnectionCheck check) : IDriveProviderAppTester
{
    public List<(string ClientId, string Secret)> Tested { get; } = [];

    public Task<DriveProviderConnectionCheck> TestAsync(
        string provider,
        string clientId,
        string clientSecret,
        CancellationToken ct
    )
    {
        Tested.Add((clientId, clientSecret));
        return Task.FromResult(check);
    }
}

internal sealed class FakeDriveProviderUrls : IDriveProviderUrlReader
{
    public IReadOnlyList<string> RedirectsFor(string provider) => [$"https://api.example.test/{provider}"];
}
