using System.Text;
using System.Text.Json;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Privacy;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// PB-08 (D-94): el personal descarga sus datos (perfil, sesiones y auditoría) por un enlace de corta vida y pide el
/// borrado de su cuenta, que llega a la bandeja de privacidad de su oficina. Las dos acciones quedan en la auditoría.
/// </summary>
public sealed class StaffDataRightsTests
{
    private readonly AccountSessionFixture _world = new(UserActorType.TenantEmployee);
    private readonly InMemoryExportStore _exports = new();

    [Fact]
    public async Task Export_holds_profile_sessions_and_audit_behind_a_short_lived_link()
    {
        var result = await ExportAsync();

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.True(result.Value.ExpiresAtUtc <= DateTime.UtcNow.AddMinutes(15));
        Assert.True(_exports.LastTtl <= TimeSpan.FromMinutes(15));

        var file = await DownloadHandler(_world.Admin.Id, result.Value.DownloadToken);
        Assert.True(file.IsSuccess);
        var text = Encoding.UTF8.GetString(file.Value.Content);
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        Assert.Equal("ada@example.com", root.GetProperty("profile").GetProperty("email").GetString());
        Assert.Equal(1, root.GetProperty("sessions").GetArrayLength());
        Assert.Equal(
            AuthAuditAction.LoginSucceeded,
            root.GetProperty("auditActivity")[0].GetProperty("action").GetString()
        );
        Assert.DoesNotContain("hashed:secret", text);

        var log = Assert.Single(_world.Audit.Logs);
        Assert.Equal(AuthAuditAction.PersonalDataExported, log.Action);
        Assert.Equal(_world.Admin.Id, log.UserId);
    }

    [Fact]
    public async Task Another_user_cannot_use_the_link()
    {
        var result = await ExportAsync();

        var file = await DownloadHandler(Guid.NewGuid(), result.Value.DownloadToken);

        Assert.True(file.IsFailure);
    }

    [Fact]
    public async Task Deletion_request_reaches_the_office_inbox_and_is_audited()
    {
        var bus = new FakeMessageBus();

        var result = await RequestMyAccountDeletionHandler.Handle(
            new RequestMyAccountDeletionCommand(_world.Tenant.Id, _world.Admin.Id, " I am leaving the firm "),
            _world.Users,
            Trail(),
            _world.UnitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var evt = Assert.Single(bus.Published.OfType<StaffPrivacyDeletionRequestedIntegrationEvent>());
        Assert.Equal(_world.Tenant.Id, evt.TenantId);
        Assert.Equal(_world.Admin.Id, evt.UserId);
        Assert.Equal("Ada Admin", evt.DisplayName);
        Assert.Equal("ada@example.com", evt.Email);
        Assert.Equal("I am leaving the firm", evt.Details);
        var log = Assert.Single(_world.Audit.Logs);
        Assert.Equal(AuthAuditAction.AccountDeletionRequested, log.Action);
        Assert.Equal(1, _world.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task A_portal_client_cannot_use_the_staff_deletion_request()
    {
        var portal = new AccountSessionFixture(UserActorType.CustomerPortal);
        var bus = new FakeMessageBus();

        var result = await RequestMyAccountDeletionHandler.Handle(
            new RequestMyAccountDeletionCommand(portal.Tenant.Id, portal.Admin.Id, null),
            portal.Users,
            new AuthAuditTrail(portal.Audit, portal.Request, portal.Correlation),
            portal.UnitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Empty(bus.Published);
    }

    private Task<BuildingBlocks.Results.Result<MyDataExportResponse>> ExportAsync() =>
        ExportMyDataHandler.Handle(
            new ExportMyDataCommand(_world.Tenant.Id, _world.Admin.Id),
            _world.Users,
            new OneSessionHistory(),
            new OneLoginAudit(),
            _exports,
            Trail(),
            _world.UnitOfWork,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<MyDataExportFile>> DownloadHandler(Guid userId, Guid token) =>
        DownloadMyDataExportHandler.Handle(
            new DownloadMyDataExportQuery(userId, token),
            _exports,
            CancellationToken.None
        );

    private AuthAuditTrail Trail() => new(_world.Audit, _world.Request, _world.Correlation);

    private sealed class InMemoryExportStore : IStaffDataExportStore
    {
        private readonly Dictionary<(Guid, Guid), byte[]> _files = [];
        public TimeSpan LastTtl { get; private set; }

        public Task<Guid> SaveAsync(Guid userId, byte[] content, TimeSpan ttl, CancellationToken ct)
        {
            var token = Guid.NewGuid();
            _files[(userId, token)] = content;
            LastTtl = ttl;
            return Task.FromResult(token);
        }

        public Task<byte[]?> GetAsync(Guid userId, Guid token, CancellationToken ct) =>
            Task.FromResult(_files.TryGetValue((userId, token), out var content) ? content : null);
    }

    private sealed class OneLoginAudit : IAuthAuditReader
    {
        public Task<(IReadOnlyList<AuthAuditLog> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            Guid? userId,
            string? action,
            DateTime? fromUtc,
            DateTime? toUtc,
            int page,
            int size,
            CancellationToken ct = default,
            Guid? targetId = null
        )
        {
            IReadOnlyList<AuthAuditLog> items =
                page == 1
                    ?
                    [
                        AuthAuditLog.Record(
                            tenantId,
                            userId,
                            AuthAuditAction.LoginSucceeded,
                            true,
                            "203.0.113.10",
                            "agent",
                            "corr"
                        ),
                    ]
                    : [];
            return Task.FromResult((items, 1));
        }
    }

    private sealed class OneSessionHistory : ISessionHistory
    {
        public Task<SessionHistoryPage> ListForUserAsync(
            Guid tenantId,
            Guid userId,
            DateTime fromUtc,
            DateTime toUtc,
            int page,
            int pageSize,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                page == 1
                    ? new SessionHistoryPage(
                        [
                            new SessionHistoryRow(
                                Guid.NewGuid(),
                                userId,
                                "Ada",
                                "Admin",
                                UserActorType.TenantEmployee,
                                "Chrome",
                                "agent",
                                "203.0.113.10",
                                "203.0.113.10",
                                SessionChannel.Web,
                                DateTime.UtcNow,
                                DateTime.UtcNow,
                                null,
                                null
                            ),
                        ],
                        1
                    )
                    : new SessionHistoryPage([], 1)
            );

        public Task<SessionHistoryPage> ListAsync(SessionHistoryFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SessionHistoryCounts> CountAsync(
            SessionHistoryScope scope,
            DateTime fromUtc,
            DateTime toUtc,
            SessionActivityWindow window,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<int> PurgeClosedBeforeAsync(
            DateTime closedBeforeUtc,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }
}
