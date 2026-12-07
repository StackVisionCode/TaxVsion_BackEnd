using System.Text;
using BuildingBlocks.Persistence;
using BuildingBlocks.Security;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Email.Accounts;
using TaxVision.Notification.Domain.Emailing.Accounts;

namespace TaxVision.Notification.Tests.EmailAccounts;

internal sealed class FakeEmailAccounts : IPlatformEmailAccountRepository
{
    public List<PlatformEmailAccount> Items { get; } = [];
    public int Reads { get; private set; }
    public bool Fails { get; set; }

    public Task<IReadOnlyList<PlatformEmailAccount>> ListAsync(CancellationToken ct)
    {
        Reads++;
        return Fails
            ? Task.FromException<IReadOnlyList<PlatformEmailAccount>>(new InvalidOperationException("db down"))
            : Task.FromResult<IReadOnlyList<PlatformEmailAccount>>([.. Items]);
    }

    public Task<PlatformEmailAccount?> GetAsync(string code, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(account => account.Code == code));

    public Task AddAsync(PlatformEmailAccount account, CancellationToken ct)
    {
        Items.Add(account);
        return Task.CompletedTask;
    }
}

internal sealed class FakeSecretProtector : ISecretProtector
{
    public bool WrongKey { get; set; }

    public string Protect(string plaintext) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

    public bool TryUnprotect(string? protectedValue, out string plaintext, out SecretUnprotectFailure failure)
    {
        failure = default;
        plaintext = WrongKey ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue!));
        return !WrongKey;
    }
}

internal sealed class FakeAccountsUnitOfWork : IUnitOfWork
{
    public int Saves { get; private set; }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        Saves++;
        return Task.FromResult(1);
    }
}

internal sealed class FakeAccountsPublisher : IIntegrationEventPublisher
{
    public List<object> Published { get; } = [];

    public Task PublishAsync<T>(T message, CancellationToken ct = default)
        where T : class
    {
        Published.Add(message);
        return Task.CompletedTask;
    }

    public Task SendToQueueAsync<T>(string queueName, T message, CancellationToken ct = default)
        where T : class => throw new NotSupportedException();
}
