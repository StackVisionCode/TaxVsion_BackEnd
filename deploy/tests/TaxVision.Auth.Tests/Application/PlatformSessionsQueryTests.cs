using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Security;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Sessions;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F5-L07: sesiones y eventos de seguridad para el equipo de Seguridad, con la IP siempre enmascarada.</summary>
public sealed class PlatformSessionsQueryTests
{
    private static readonly Guid Office = Guid.Parse("30000000-0000-0000-0000-0000000007a1");

    [Fact]
    public async Task Ip_is_always_masked()
    {
        var reader = new FakeReader();
        var bus = new FakeMessageBus();

        var sessions = await ListPlatformSessionsHandler.Handle(
            new ListPlatformSessionsQuery(Office, Operator: AuthOperatorStamps.Operator),
            reader,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );
        var events = await ListPlatformSecurityEventsHandler.Handle(
            new ListPlatformSecurityEventsQuery(Office, Operator: AuthOperatorStamps.Operator),
            reader,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.True(sessions.IsSuccess, sessions.IsFailure ? sessions.Error.Message : null);
        Assert.Equal(["203.0.113.0/24", "2001:db8:abcd::/48", null], sessions.Value.Items.Select(row => row.MaskedIp));
        Assert.True(events.IsSuccess, events.IsFailure ? events.Error.Message : null);
        Assert.Equal("198.51.100.0/24", Assert.Single(events.Value.Items).MaskedIp);

        // Ninguna propiedad lleva la IP completa, el agente ni los detalles del evento.
        foreach (var type in new[] { typeof(PlatformSessionResponse), typeof(PlatformSecurityEventResponse) })
        {
            var names = type.GetProperties().Select(property => property.Name).ToList();
            Assert.DoesNotContain("IpAddress", names);
            Assert.DoesNotContain("UserAgent", names);
            Assert.DoesNotContain("DetailsJson", names);
        }

        // Solo acciones de seguridad y lectura sensible auditada.
        Assert.Contains(AuthAuditAction.LoginFailed, reader.RequestedActions);
        Assert.DoesNotContain(AuthAuditAction.TokenRefreshed, reader.RequestedActions);
        var audits = bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().ToList();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, audit => Assert.True(audit.IsSensitiveRead));
    }

    [Fact]
    public async Task Events_range_is_capped()
    {
        var result = await ListPlatformSecurityEventsHandler.Handle(
            new ListPlatformSecurityEventsQuery(
                FromUtc: DateTime.UtcNow.AddDays(-40),
                ToUtc: DateTime.UtcNow,
                Operator: AuthOperatorStamps.Operator
            ),
            new FakeReader(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal(PlatformSecurityErrors.RangeTooLong, result.Error);
    }

    [Theory]
    [InlineData(nameof(PlatformSecurityController.Sessions), PlatformPermissions.SecuritySessionsRead)]
    [InlineData(nameof(PlatformSecurityController.Events), PlatformPermissions.SecurityEventsRead)]
    public void Each_read_requires_its_permission(string actionName, string permission)
    {
        var action = typeof(PlatformSecurityController).GetMethod(actionName)!;

        Assert.Equal(
            HasPermissionAttribute.PolicyPrefix + permission,
            action.GetCustomAttribute<HasPermissionAttribute>()!.Policy
        );
    }

    private sealed class FakeReader : IPlatformSecurityReader
    {
        public IReadOnlyCollection<string> RequestedActions { get; private set; } = [];

        public Task<PagedResult<PlatformSessionRow>> ListActiveSessionsAsync(
            Guid? tenantId,
            Guid? userId,
            int page,
            int size,
            CancellationToken ct
        )
        {
            var now = DateTime.UtcNow;
            IReadOnlyList<PlatformSessionRow> rows =
            [
                new(Guid.NewGuid(), Office, Guid.NewGuid(), SessionChannel.Web, "Chrome", "203.0.113.45", now, now),
                new(
                    Guid.NewGuid(),
                    Office,
                    Guid.NewGuid(),
                    SessionChannel.Mobile,
                    "iPhone",
                    "2001:db8:abcd:12::1",
                    now,
                    now
                ),
                new(Guid.NewGuid(), Office, Guid.NewGuid(), SessionChannel.Web, null, "not-an-ip", now, now),
            ];
            return Task.FromResult(new PagedResult<PlatformSessionRow>(rows, page, size, rows.Count));
        }

        public Task<PagedResult<PlatformSecurityEventRow>> ListSecurityEventsAsync(
            Guid? tenantId,
            IReadOnlyCollection<string> actions,
            DateTime fromUtc,
            DateTime toUtc,
            int page,
            int size,
            CancellationToken ct
        )
        {
            RequestedActions = actions;
            IReadOnlyList<PlatformSecurityEventRow> rows =
            [
                new(
                    Guid.NewGuid(),
                    Office,
                    Guid.NewGuid(),
                    AuthAuditAction.LoginFailed,
                    false,
                    "TenantEmployee",
                    null,
                    null,
                    "198.51.100.23",
                    DateTime.UtcNow
                ),
            ];
            return Task.FromResult(new PagedResult<PlatformSecurityEventRow>(rows, page, size, rows.Count));
        }
    }
}
