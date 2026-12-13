using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Persistence.Repositories;

namespace TaxVision.Postmaster.Tests.Integration;

/// <summary>CA-18 (D-100) contra SQL Server real: cuál es el respaldo y que el cambio de proveedor se guarda.</summary>
[Collection(PostmasterTemporaryDatabase.Collection)]
public sealed class SystemEmailProviderBackupIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime Created = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly PostmasterTemporaryDatabase _database = new("pmsbackup");

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    private static SystemEmailProvider Provider(string code, DateTime createdAtUtc) =>
        SystemEmailProvider
            .Create(
                providerCode: code,
                displayName: code,
                providerType: EmailProviderType.Smtp,
                fromAddressDefault: "no-reply@taxoffix.com",
                fromDisplayNameDefault: "TaxOffix",
                host: $"{code}.example.com",
                port: 587,
                useTls: true,
                username: null,
                passwordCipher: null,
                rateLimitPerMinute: 60,
                createdAtUtc: createdAtUtc
            )
            .Value;

    [Fact(Timeout = 120_000)]
    public async Task The_backup_is_the_second_enabled_provider_by_creation()
    {
        await using (var seed = _database.NewContext())
        {
            ISystemEmailProviderRepository repository = new SystemEmailProviderRepository(seed);
            await repository.AddAsync(Provider("backup", Created.AddMinutes(5)));
            await repository.AddAsync(Provider("system-smtp", Created));
            await seed.SaveChangesAsync();
        }

        await using var read = _database.NewContext();
        ISystemEmailProviderRepository reader = new SystemEmailProviderRepository(read);
        var primary = await reader.GetEnabledDefaultAsync();
        var backup = await reader.GetEnabledBackupAsync();

        Assert.Equal("system-smtp", primary.Value.ProviderCode);
        Assert.Equal("backup", backup!.ProviderCode);
    }

    [Fact(Timeout = 120_000)]
    public async Task Without_a_second_provider_there_is_no_backup()
    {
        await using (var seed = _database.NewContext())
        {
            await new SystemEmailProviderRepository(seed).AddAsync(Provider("system-smtp", Created));
            await seed.SaveChangesAsync();
        }

        await using var read = _database.NewContext();
        Assert.Null(await new SystemEmailProviderRepository(read).GetEnabledBackupAsync());
    }

    [Fact(Timeout = 120_000)]
    public async Task The_switch_is_saved_with_the_message()
    {
        var message = SentMessage
            .Queue(
                tenantId: Guid.NewGuid(),
                idempotencyKey: Guid.NewGuid().ToString("N"),
                subject: "Your code",
                fromAddress: "no-reply@taxoffix.com",
                stream: EmailStream.Transactional,
                providerCode: "system-smtp",
                notificationLogId: null,
                correlationId: null,
                fromDisplayName: null,
                replyTo: null,
                templateKey: null,
                queuedAtUtc: Created
            )
            .Value;
        message.AddRecipient("cliente@example.com", RecipientType.To, null);
        message.MarkAsSending();
        message.SwitchToBackupProvider("421 try later", "backup", "no-reply@taxoffix.com", Created);
        message.MarkAsSent("id-1", Created);
        await using (var write = _database.NewContext())
        {
            write.SentMessages.Add(message);
            await write.SaveChangesAsync();
        }

        await using var read = _database.NewContext();
        var events = read.SentMessageEvents.IgnoreQueryFilters().Where(e => e.SentMessageId == message.Id).ToList();
        var attempts = read.DeliveryAttempts.IgnoreQueryFilters().Where(a => a.SentMessageId == message.Id).ToList();

        Assert.Contains(events, e => e.EventType == SentMessageEventType.Failover);
        Assert.Equal(2, attempts.Count);
        Assert.Equal("backup", read.SentMessages.IgnoreQueryFilters().Single(m => m.Id == message.Id).ProviderCode);
    }
}
