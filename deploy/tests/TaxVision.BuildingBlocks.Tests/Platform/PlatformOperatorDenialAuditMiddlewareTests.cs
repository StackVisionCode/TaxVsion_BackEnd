using System.Net;
using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wolverine;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Platform;

/// <summary>PC-15: el 403 a un operador queda como "Denied"; nada para la oficina ni para lo permitido.</summary>
public sealed class PlatformOperatorDenialAuditMiddlewareTests
{
    private static readonly Guid OperatorId = Guid.Parse("6f0c1d55-0e4b-4c33-9a0e-5b8b7c2a1f02");
    private static readonly Guid Office = Guid.Parse("0a3e5b7c-9d1f-4a2b-8c3d-4e5f6a7b8c9d");

    [Fact]
    public async Task Forbidden_operator_request_is_recorded_as_denied()
    {
        var (context, published) = Context(ActorType.PlatformAdmin);

        await Run(context, StatusCodes.Status403Forbidden);

        var record = Assert.IsType<PlatformOperatorActionRecordedIntegrationEvent>(Assert.Single(published));
        Assert.Equal(PlatformOperatorActionOutcomes.Denied, record.Outcome);
        Assert.Equal(PlatformOperatorDenialAuditMiddleware.Action, record.Action);
        Assert.Equal(PlatformOperatorDenialAuditMiddleware.ResourceType, record.ResourceType);
        Assert.Equal("GET wallet/tenants/{tenantId:guid}/ledger", record.ResourceId);
        Assert.Equal(Office, record.TargetTenantId);
        Assert.Equal(OperatorId, record.OperatorUserId);
        Assert.Equal("Wallet", record.SourceService);
        Assert.Equal("198.51.100.0/24", record.IpMasked);
        Assert.False(record.IsSensitiveRead);
    }

    [Fact]
    public async Task Allowed_operator_request_is_not_recorded()
    {
        var (context, published) = Context(ActorType.PlatformAdmin);

        await Run(context, StatusCodes.Status200OK);

        Assert.Empty(published);
    }

    [Fact]
    public async Task Office_denial_is_not_recorded()
    {
        var (context, published) = Context(ActorType.TenantAdmin);

        await Run(context, StatusCodes.Status403Forbidden);

        Assert.Empty(published);
    }

    private static Task Run(HttpContext context, int status) =>
        new PlatformOperatorDenialAuditMiddleware(
            next: c =>
            {
                c.Response.StatusCode = status;
                return Task.CompletedTask;
            },
            "Wallet",
            NullLogger<PlatformOperatorDenialAuditMiddleware>.Instance
        ).InvokeAsync(context);

    private static (DefaultHttpContext Context, List<object> Published) Context(ActorType actor)
    {
        var correlation = new CorrelationContext();
        correlation.Set("trace-9");
        var bus = DispatchProxy.Create<IMessageBus, RecordingBus>();
        var published = ((RecordingBus)(object)bus).Published;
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
                .AddSingleton(Options.Create(new PlatformAuditOptions { Enabled = true }))
                .AddSingleton(bus)
                .BuildServiceProvider(),
        };
        context.Request.Method = "GET";
        context.Request.RouteValues["tenantId"] = Office.ToString();
        context.SetEndpoint(
            new RouteEndpoint(
                _ => Task.CompletedTask,
                RoutePatternFactory.Parse("wallet/tenants/{tenantId:guid}/ledger"),
                0,
                EndpointMetadataCollection.Empty,
                "ledger"
            )
        );
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.9");
        return (context, published);
    }

    // Bus mínimo: guarda lo publicado y no admite nada más.
    public class RecordingBus : DispatchProxy
    {
        public List<object> Published { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IMessageBus.PublishAsync))
                throw new NotSupportedException(targetMethod?.Name);
            Published.Add(args![0]!);
            return ValueTask.CompletedTask;
        }
    }
}
