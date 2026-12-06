using System.Net;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Tenancy;
using TaxVision.BuildingBlocks.Tests.Tenancy;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Platform;

public sealed class PlatformOperatorAuditTests
{
    private static readonly Guid OperatorId = Guid.Parse("6f0c1d55-0e4b-4c33-9a0e-5b8b7c2a1f01");
    private static readonly Guid TargetTenant = Guid.Parse("0a6a2a7e-34d4-4bb5-a3b0-8f9a3c5d7e11");

    private static readonly PlatformOperatorAction SuspendTenant = new("tenant.office.suspend", "Tenant", "tenant-1")
    {
        TargetTenantId = TargetTenant,
        Reason = "Customer asked to pause the office",
        TicketId = "SUP-1234",
        Before = new { status = "Active" },
        After = new { status = "Suspended" },
    };

    [Fact]
    public void Builds_record_from_operator_principal()
    {
        var result = PlatformOperatorAudit.Build(
            new PlatformAuditOptions { Enabled = true },
            Principal(ActorType.PlatformAdmin),
            IPAddress.Parse("203.0.113.77"),
            "Tenant",
            SuspendTenant
        );

        Assert.True(result.IsSuccess);
        var record = Assert.IsType<PlatformOperatorActionRecordedIntegrationEvent>(result.Value);
        Assert.Equal(PlatformTenant.Id, record.TenantId);
        Assert.Equal(OperatorId, record.OperatorUserId);
        Assert.Equal("tenant.office.suspend", record.Action);
        Assert.Equal("Tenant", record.ResourceType);
        Assert.Equal("tenant-1", record.ResourceId);
        Assert.Equal(TargetTenant, record.TargetTenantId);
        Assert.Equal(PlatformOperatorActionOutcomes.Succeeded, record.Outcome);
        Assert.Equal("Customer asked to pause the office", record.Reason);
        Assert.Equal("SUP-1234", record.TicketId);
        Assert.Equal("{\"status\":\"Active\"}", record.BeforeJson);
        Assert.Equal("{\"status\":\"Suspended\"}", record.AfterJson);
        Assert.False(record.IsSensitiveRead);
        Assert.Equal("203.0.113.0/24", record.IpMasked);
        Assert.Equal("Tenant", record.SourceService);
    }

    [Theory]
    [InlineData("2001:db8:abcd:12:3456::1", "2001:db8:abcd::/48")]
    [InlineData("::ffff:198.51.100.9", "198.51.100.0/24")]
    public void Masks_ip_to_network_prefix(string ip, string expected) =>
        Assert.Equal(expected, OperatorIpMask.Mask(IPAddress.Parse(ip)));

    [Fact]
    public async Task Does_nothing_for_office_actors()
    {
        var bus = new FakeMessageBus(); // Si publicara, PublishAsync lanza.
        var options = new PlatformAuditOptions { Enabled = true };

        foreach (
            var actor in new[]
            {
                ActorType.TenantAdmin,
                ActorType.TenantEmployee,
                ActorType.CustomerPortal,
                ActorType.Service,
            }
        )
        {
            var built = PlatformOperatorAudit.Build(options, Principal(actor), null, "Tenant", SuspendTenant);
            Assert.True(built.IsSuccess);
            Assert.Null(built.Value);

            var recorded = await PlatformOperatorAudit.RecordAsync(
                bus,
                options,
                Principal(actor),
                null,
                "Tenant",
                SuspendTenant
            );
            Assert.True(recorded.IsSuccess);
        }
    }

    [Fact]
    public async Task Does_nothing_when_disabled()
    {
        var options = new PlatformAuditOptions();
        Assert.False(options.Enabled);

        var built = PlatformOperatorAudit.Build(
            options,
            Principal(ActorType.PlatformAdmin),
            null,
            "Tenant",
            SuspendTenant
        );
        Assert.True(built.IsSuccess);
        Assert.Null(built.Value);

        var recorded = await PlatformOperatorAudit.RecordAsync(
            new FakeMessageBus(),
            options,
            Principal(ActorType.PlatformAdmin),
            null,
            "Tenant",
            SuspendTenant
        );
        Assert.True(recorded.IsSuccess);
    }

    [Fact]
    public void Rejects_snapshot_with_sensitive_keys()
    {
        var result = PlatformOperatorAudit.Build(
            new PlatformAuditOptions { Enabled = true },
            Principal(ActorType.PlatformAdmin),
            null,
            "Tenant",
            SuspendTenant with
            {
                After = new { customer = new { ssn = "123-45-6789" } },
            }
        );

        Assert.True(result.IsFailure);
        Assert.Equal(AuditSnapshotGuard.Rejected.Code, result.Error.Code);
    }

    [Fact]
    public void Rejects_short_reason_when_sent()
    {
        var result = PlatformOperatorAudit.Build(
            new PlatformAuditOptions { Enabled = true },
            Principal(ActorType.PlatformAdmin),
            null,
            "Tenant",
            SuspendTenant with
            {
                Reason = "short",
            }
        );

        Assert.True(result.IsFailure);
        Assert.Equal(PlatformReason.Invalid.Code, result.Error.Code);
    }

    private static ClaimsPrincipal Principal(ActorType actor) =>
        new(
            new ClaimsIdentity(
                [new Claim("sub", OperatorId.ToString()), new Claim(ClaimNames.ActorType, actor.ToString())],
                "test"
            )
        );
}
