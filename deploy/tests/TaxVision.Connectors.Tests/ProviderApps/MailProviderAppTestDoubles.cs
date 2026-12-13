using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Providers.Platform;

namespace TaxVision.Connectors.Tests.ProviderApps;

internal static class MailApps
{
    public const string GoogleId = "100-old.apps.googleusercontent.com";
    public const string NewGoogleId = "200-new.apps.googleusercontent.com";
    public const string MicrosoftId = "11111111-1111-4111-8111-111111111111";
    public const string NewMicrosoftId = "22222222-2222-4222-8222-222222222222";

    public static MailAppCredentials Google(
        string clientId = GoogleId,
        bool current = true,
        string? topic = "projects/old/topics/gmail-push",
        string? audience = "https://push.example.test/connectors/webhooks/gmail-push"
    ) => new(ProviderCode.Gmail, clientId, "google-secret", "common", topic, audience, null, current);

    public static MailAppCredentials Microsoft(
        string clientId = MicrosoftId,
        bool current = true,
        string? notificationSecret = "graph-state"
    ) => new(ProviderCode.Graph, clientId, "microsoft-secret", "common", null, null, notificationSecret, current);

    public static Dictionary<string, string?> GoogleValues(string clientId, string? secret) =>
        new()
        {
            [MailProviderAppFields.ClientId] = clientId,
            [MailProviderAppFields.ClientSecret] = secret,
            [MailProviderAppFields.PushTopic] = "projects/new/topics/gmail-push",
            [MailProviderAppFields.PushAudience] = "https://api.example.test/connectors/webhooks/gmail-push",
        };
}

internal sealed class FakeMailProviderApps(params MailAppCredentials[] apps) : IMailProviderApps, IMailboxAppReader
{
    /// <summary>Simula base o llave caídas.</summary>
    public bool Unavailable { get; init; }

    public Result<MailAppCredentials> Current(ProviderCode provider) =>
        apps.FirstOrDefault(app => app.Provider == provider && app.IsCurrent) is { } app
            ? Result.Success(app)
            : Result.Failure<MailAppCredentials>(MailProviderAppLookupErrors.NotConfigured);

    public Task<Result<MailAppCredentials>> FindAsync(ProviderCode provider, string clientId, CancellationToken ct) =>
        Task.FromResult(
            Unavailable ? Result.Failure<MailAppCredentials>(MailProviderAppLookupErrors.Unavailable)
            : apps.FirstOrDefault(app => app.Provider == provider && app.ClientId == clientId) is { } app
                ? Result.Success(app)
            : Result.Failure<MailAppCredentials>(MailProviderAppLookupErrors.Unknown)
        );

    public IReadOnlyList<MailAppCredentials> All(ProviderCode provider) =>
        apps.Where(app => app.Provider == provider).ToList();

    public Task<Result<MailAppCredentials>> ForAccountAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Result.Success(apps[0]));
}

internal sealed class FakeMailProviderAppRepository : IMailProviderAppRepository
{
    public List<MailProviderApp> Apps { get; } = [];
    public Dictionary<(ProviderCode, string), int> Mailboxes { get; } = [];
    public bool Fails { get; set; }

    public Task<IReadOnlyList<MailProviderApp>> ListAsync(CancellationToken ct) =>
        Fails
            ? throw new InvalidOperationException("database down")
            : Task.FromResult<IReadOnlyList<MailProviderApp>>(Apps.ToList());

    public Task<MailProviderApp?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Apps.Find(app => app.Id == id));

    public Task AddAsync(MailProviderApp app, CancellationToken ct)
    {
        Apps.Add(app);
        return Task.CompletedTask;
    }

    public void Remove(MailProviderApp app) => Apps.Remove(app);

    public Task<IReadOnlyDictionary<(ProviderCode Provider, string ClientId), int>> CountMailboxesAsync(
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyDictionary<(ProviderCode Provider, string ClientId), int>>(Mailboxes);
}

internal sealed class FakeMailProviderAppTester(MailProviderConnectionCheck check) : IMailProviderAppTester
{
    public List<(string ClientId, string Secret)> Tested { get; } = [];

    public Task<MailProviderConnectionCheck> TestAsync(
        ProviderCode provider,
        string clientId,
        string clientSecret,
        string? directoryId,
        CancellationToken ct
    )
    {
        Tested.Add((clientId, clientSecret));
        return Task.FromResult(check);
    }
}

internal sealed class FakeMailProviderUrls : IMailProviderUrlReader
{
    public MailProviderUrls For(ProviderCode provider) => new([$"https://api.example.test/{provider}"], []);
}
