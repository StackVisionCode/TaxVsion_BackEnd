using System.Net;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Platform;

/// <summary>F1-10 (PC-03): ticket obligatorio en las acciones de operador sobre una oficina.</summary>
public sealed class PlatformTicketTests
{
    private static readonly Guid OperatorId = Guid.Parse("6f0c1d55-0e4b-4c33-9a0e-5b8b7c2a1f01");
    private static readonly Guid Office = Guid.Parse("0a6a2a7e-34d4-4bb5-a3b0-8f9a3c5d7e11");

    private static readonly PlatformOperatorAction OfficeAction = new("tenant.office.suspend", "Tenant", "tenant-1")
    {
        TargetTenantId = Office,
    };

    [Fact]
    public void Office_action_without_ticket_is_rejected_when_required()
    {
        var result = PlatformOperatorAudit.BuildFor(Stamp(ticket: null, required: true), "Tenant", OfficeAction);

        Assert.True(result.IsFailure);
        Assert.Equal(PlatformTicket.Required, result.Error);
    }

    [Fact]
    public void Sensitive_read_of_an_office_without_ticket_is_rejected_when_required()
    {
        var read = OfficeAction with { IsSensitiveRead = true };

        var result = PlatformOperatorAudit.BuildFor(Stamp(ticket: null, required: true), "Wallet", read);

        Assert.Equal(PlatformTicket.Required, result.Error);
    }

    [Fact]
    public void Office_action_takes_the_ticket_of_the_stamp()
    {
        var result = PlatformOperatorAudit.BuildFor(Stamp("SUP-1234", required: true), "Tenant", OfficeAction);

        var record = Assert.IsType<PlatformOperatorActionRecordedIntegrationEvent>(result.Value);
        Assert.Equal("SUP-1234", record.TicketId);
    }

    [Fact]
    public void Platform_wide_action_does_not_need_a_ticket()
    {
        var platformWide = new PlatformOperatorAction("wallet.prices_published", "PriceBookVersion", "3");
        var onPlatform = platformWide with { TargetTenantId = PlatformTenant.Id };

        Assert.True(PlatformOperatorAudit.BuildFor(Stamp(null, required: true), "Wallet", platformWide).IsSuccess);
        Assert.True(PlatformOperatorAudit.BuildFor(Stamp(null, required: true), "Wallet", onPlatform).IsSuccess);
    }

    [Fact]
    public void Denied_attempt_is_recorded_without_ticket()
    {
        var denied = OfficeAction with { Outcome = PlatformOperatorActionOutcomes.Denied };

        Assert.True(PlatformOperatorAudit.BuildFor(Stamp(null, required: true), "Tenant", denied).IsSuccess);
    }

    [Fact]
    public void Without_the_requirement_nothing_changes()
    {
        Assert.True(PlatformOperatorAudit.BuildFor(Stamp(null, required: false), "Tenant", OfficeAction).IsSuccess);
    }

    [Theory]
    [InlineData("  SUP-1234 ", "SUP-1234")]
    [InlineData("#4521", "#4521")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("bad ticket", null)]
    [InlineData("<script>", null)]
    public void Ticket_is_normalized(string raw, string? expected) =>
        Assert.Equal(expected, PlatformTicket.Normalize(raw));

    [Fact]
    public void Ticket_longer_than_the_limit_is_ignored() =>
        Assert.Null(PlatformTicket.Normalize(new string('A', PlatformTicket.MaxLength + 1)));

    [Fact]
    public void Operator_request_carries_the_ticket_header_and_the_requirement()
    {
        var context = Context(requireTicket: true);
        context.Request.Headers[PlatformTicket.HeaderName] = " SUP-77 ";

        var stamp = context.GetPlatformOperatorStamp();

        Assert.NotNull(stamp);
        Assert.Equal("SUP-77", stamp!.TicketId);
        Assert.True(stamp.TicketRequired);
        Assert.Equal("SUP-77", context.GetPlatformTicket());
    }

    [Fact]
    public void Operator_request_without_header_has_no_ticket()
    {
        var stamp = Context(requireTicket: false).GetPlatformOperatorStamp();

        Assert.NotNull(stamp);
        Assert.Null(stamp!.TicketId);
        Assert.False(stamp.TicketRequired);
    }

    private static PlatformOperatorStamp Stamp(string? ticket, bool required) =>
        new(OperatorId, "203.0.113.77", "trace-1", ticket, required);

    private static DefaultHttpContext Context(bool requireTicket)
    {
        var correlation = new CorrelationContext();
        correlation.Set("trace-7");
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim("sub", OperatorId.ToString()),
                        new Claim(ClaimNames.ActorType, ActorType.PlatformAdmin.ToString()),
                    ],
                    "test"
                )
            ),
            RequestServices = new ServiceCollection()
                .AddSingleton<ICorrelationContext>(correlation)
                .AddSingleton(
                    Options.Create(
                        new PlatformAuditOptions { Enabled = true, RequireTicketForOfficeActions = requireTicket }
                    )
                )
                .BuildServiceProvider(),
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.9");
        return context;
    }
}
