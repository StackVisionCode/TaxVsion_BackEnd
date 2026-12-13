using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Infrastructure.Persistence;

namespace TaxVision.Sms.Tests.Integration;

/// <summary>SP-03: el detalle por id del CRM aplica el mismo filtro de origen que la lista ("crm-sms").</summary>
public sealed class SmsMessageDetailSourceIntegrationTests : IAsyncLifetime
{
    private const string CrmSource = "crm-sms";
    private readonly Guid _tenant = Guid.NewGuid();

    [Fact]
    public async Task A_system_message_is_not_returned_by_the_crm_detail()
    {
        var systemId = await SeedAsync("signature:otp");
        var crmId = await SeedAsync(CrmSource);
        await using var db = NewContext();
        var reader = new SmsReadService(db);

        Assert.Null(await reader.GetMessageByIdAsync(_tenant, systemId, sourceContext: CrmSource));
        Assert.NotNull(await reader.GetMessageByIdAsync(_tenant, crmId, sourceContext: CrmSource));
    }

    private async Task<Guid> SeedAsync(string source)
    {
        var message = SmsMessage
            .Create(
                _tenant,
                Guid.NewGuid(),
                PhoneE164.Create("+15550201234").Value,
                SmsBody.Create("Your code is 123456").Value,
                Guid.NewGuid().ToString("N"),
                "corr",
                Guid.NewGuid(),
                "fake",
                source,
                [],
                DateTime.UtcNow
            )
            .Value;
        await using var db = NewContext();
        db.SmsMessages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    private static SmsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<SmsDbContext>().UseSqlServer(SmsIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.SmsMessages.IgnoreQueryFilters().Where(m => m.TenantId == _tenant).ExecuteDeleteAsync();
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
