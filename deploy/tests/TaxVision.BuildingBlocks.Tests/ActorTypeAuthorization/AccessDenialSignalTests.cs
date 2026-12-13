using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>
/// SP-37: cada 403 deja la señal (oficina, usuario) para la alerta de accesos denegados. Sin señal registrada no pasa
/// nada; los cubos son de un minuto y se leen por rango.
/// </summary>
public sealed class AccessDenialSignalTests
{
    private sealed class RecordingSignal : IAccessDenialSignal
    {
        public List<(Guid TenantId, Guid UserId)> Recorded { get; } = [];

        public void Record(Guid tenantId, Guid userId) => Recorded.Add((tenantId, userId));
    }

    private static HttpContext Context(IServiceProvider services, Guid? tenantId, Guid? userId)
    {
        var claims = new List<Claim>();
        if (tenantId is { } tenant)
            claims.Add(new Claim(ClaimNames.TenantId, tenant.ToString()));
        if (userId is { } user)
            claims.Add(new Claim("sub", user.ToString()));
        return new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")),
        };
    }

    [Fact]
    public void Denial_of_a_signed_in_user_is_recorded_once()
    {
        var signal = new RecordingSignal();
        var services = new ServiceCollection().AddSingleton<IAccessDenialSignal>(signal).BuildServiceProvider();
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();

        AuthorizationDenial.PermissionDenied.ToProblemDetails(Context(services, tenant, user));

        Assert.Equal([(tenant, user)], signal.Recorded);
    }

    [Fact]
    public void Anonymous_denial_is_not_recorded_and_no_signal_means_nothing_changes()
    {
        var signal = new RecordingSignal();
        var services = new ServiceCollection().AddSingleton<IAccessDenialSignal>(signal).BuildServiceProvider();

        AuthorizationDenial.PermissionDenied.ToProblemDetails(Context(services, Guid.NewGuid(), null));
        var problem = AuthorizationDenial.PermissionDenied.ToProblemDetails(
            Context(new ServiceCollection().BuildServiceProvider(), Guid.NewGuid(), Guid.NewGuid())
        );

        Assert.Empty(signal.Recorded);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.Status);
    }

    [Fact]
    public void Buckets_cover_each_minute_of_the_range()
    {
        var from = new DateTime(2026, 12, 11, 10, 58, 30, DateTimeKind.Utc);
        var to = new DateTime(2026, 12, 11, 11, 1, 5, DateTimeKind.Utc);

        var keys = AccessDenialBuckets.KeysBetween(from, to);

        Assert.Equal(
            [
                "security:access-denied:202612111058",
                "security:access-denied:202612111059",
                "security:access-denied:202612111100",
                "security:access-denied:202612111101",
            ],
            keys
        );
    }

    [Fact]
    public void Field_round_trips_tenant_and_user()
    {
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();

        Assert.True(AccessDenialBuckets.TryParseField(AccessDenialBuckets.Field(tenant, user), out var parsed));
        Assert.Equal((tenant, user), parsed);
        Assert.False(AccessDenialBuckets.TryParseField("garbage", out _));
    }
}
