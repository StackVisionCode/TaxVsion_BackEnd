using System.Net;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Platform;

/// <summary>V2-F2-L04: sello del operador que viaja en el comando; la Api solo sella con la auditoría encendida.</summary>
public sealed class PlatformOperatorStampTests
{
    private static readonly Guid OperatorId = Guid.Parse("6f0c1d55-0e4b-4c33-9a0e-5b8b7c2a1f01");
    private static readonly PlatformOperatorAction Action = new("tenant.status.changed", "Tenant", "tenant-1");

    [Fact]
    public void Stamp_builds_record_with_its_ip_and_trace()
    {
        var result = PlatformOperatorAudit.BuildFor(
            new PlatformOperatorStamp(OperatorId, "203.0.113.77", "trace-42"),
            "Tenant",
            Action
        );

        var record = Assert.IsType<PlatformOperatorActionRecordedIntegrationEvent>(result.Value);
        Assert.Equal(OperatorId, record.OperatorUserId);
        Assert.Equal("203.0.113.0/24", record.IpMasked);
        Assert.Equal("trace-42", record.CorrelationId);
        Assert.Equal("Tenant", record.SourceService);
    }

    [Fact]
    public void Without_stamp_nothing_is_recorded()
    {
        var result = PlatformOperatorAudit.BuildFor(stamp: null, "Tenant", Action);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Operator_request_gets_a_stamp()
    {
        var context = Context(ActorType.PlatformAdmin);

        var stamp = context.GetPlatformOperatorStamp();

        Assert.Equal(new PlatformOperatorStamp(OperatorId, "198.51.100.9", "trace-7"), stamp);
    }

    [Fact]
    public void Office_request_gets_no_stamp()
    {
        Assert.Null(Context(ActorType.TenantAdmin).GetPlatformOperatorStamp());
    }

    [Fact]
    public void Disabled_audit_gets_no_stamp()
    {
        Assert.Null(Context(ActorType.PlatformAdmin, auditEnabled: false).GetPlatformOperatorStamp());
    }

    [Fact]
    public void Context_without_services_gets_no_stamp()
    {
        var context = new DefaultHttpContext();

        Assert.Null(context.GetPlatformOperatorStamp());
    }

    private static DefaultHttpContext Context(ActorType actor, bool auditEnabled = true)
    {
        var correlation = new CorrelationContext();
        correlation.Set("trace-7");
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [new Claim("sub", OperatorId.ToString()), new Claim(ClaimNames.ActorType, actor.ToString())],
                    "test"
                )
            ),
            RequestServices = new ServiceCollection()
                .AddSingleton<ICorrelationContext>(correlation)
                .AddSingleton(Options.Create(new PlatformAuditOptions { Enabled = auditEnabled }))
                .BuildServiceProvider(),
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.9");
        return context;
    }
}
