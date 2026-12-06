using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Legal;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Time;
using TaxVision.CloudStorage.Tests.Application;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// V2-F8-L10 contra el SQL Server real: con el contexto de la oficina de plataforma (token del operador), el aviso
/// DMCA se guarda con la oficina dueña del archivo y el archivo queda bloqueado y retenido.
/// </summary>
public sealed class DmcaNoticeTargetTenantIntegrationTests : IAsyncLifetime
{
    private readonly Guid _officeTenant = Guid.NewGuid();
    private readonly Guid _operatorTenant = Guid.NewGuid();
    private Guid _fileId;

    public async Task InitializeAsync()
    {
        var file = AvailableFile();
        _fileId = file.Id;
        await using var db = NewContext(_officeTenant);
        db.Files.Add(file);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext(_officeTenant);
        await db.DmcaNotices.IgnoreQueryFilters().Where(n => n.TenantId == _officeTenant).ExecuteDeleteAsync();
        await db.AccessLogs.IgnoreQueryFilters().Where(l => l.TenantId == _officeTenant).ExecuteDeleteAsync();
        await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == _officeTenant).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Records_the_notice_under_the_file_tenant_from_an_operator_context()
    {
        var bus = new FakeMessageBus();
        Guid noticeId;
        await using (var db = NewContext(_operatorTenant))
        {
            var result = await RegisterDmcaTakedownHandler.Handle(
                new RegisterDmcaTakedownCommand(
                    _officeTenant,
                    Guid.NewGuid(),
                    _fileId,
                    "Acme Rights Holder",
                    "legal@acme.example",
                    "A photograph of the Golden Gate Bridge",
                    "The same photograph re-uploaded without permission",
                    SwornStatementAccepted: true,
                    new RequestAuditContext(null, null, "it-dmca"),
                    "Valid notice received by the legal team"
                ),
                new FileObjectRepository(db),
                new DmcaNoticeRepository(db),
                new StorageAuditRepository(db),
                new SystemClock(),
                db,
                bus,
                CancellationToken.None
            );
            Assert.True(result.IsSuccess);
            noticeId = result.Value;
        }

        await using var read = NewContext(_officeTenant);
        var notice = await read.DmcaNotices.IgnoreQueryFilters().SingleAsync(n => n.Id == noticeId);
        Assert.Equal(_officeTenant, notice.TenantId);
        var file = await read.Files.IgnoreQueryFilters().SingleAsync(f => f.Id == _fileId);
        Assert.Equal(FileStatus.BlockedByPolicy, file.Status);
        Assert.True(file.IsLegalHeld);
        Assert.Equal(_officeTenant, Assert.Single(bus.Published.OfType<DmcaNoticeRecordedIntegrationEvent>()).TenantId);
    }

    private FileObject AvailableFile()
    {
        var key = ObjectKey.Create($"tenants/{_officeTenant:N}/tenant/documents/2025/{Guid.NewGuid():N}.pdf").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                _officeTenant,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2025,
                key,
                "return.pdf",
                "application/pdf",
                10,
                Guid.NewGuid(),
                DateTime.UtcNow,
                DateTime.UtcNow.AddHours(24)
            )
            .Value;
        file.MarkPendingScan(DateTime.UtcNow);
        file.MarkScanning();
        file.MarkAvailable(ChecksumSha256.Create(new string('a', 64)).Value, "application/pdf", DateTime.UtcNow);
        return file;
    }

    private static CloudStorageDbContext NewContext(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
