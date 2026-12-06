using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Calendar.Api.Controllers;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Domain.PublicBookings;
using Xunit;

namespace TaxVision.Calendar.Tests.Api;

/// <summary>Las páginas públicas y sus demos son de la plataforma: ninguna acción se abre a una oficina.</summary>
public sealed class PlatformBookingPagesControllerTests
{
    private static readonly Type Controller = typeof(PlatformBookingPagesController);

    private static List<MethodInfo> Actions() =>
        [
            .. Controller
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()),
        ];

    [Fact]
    public void Only_a_platform_admin_gets_in()
    {
        var allowed = Controller.GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(allowed);
        Assert.Equal([ActorType.PlatformAdmin], allowed.ActorTypes);
    }

    [Fact]
    public void No_action_is_anonymous_widens_the_actors_or_skips_the_rate_limit()
    {
        var actions = Actions();

        Assert.Equal(35, actions.Count);
        foreach (var action in actions)
        {
            Assert.Null(action.GetCustomAttribute<AllowAnonymousAttribute>());
            Assert.Null(action.GetCustomAttribute<AllowActorTypesAttribute>());
            Assert.NotNull(action.GetCustomAttribute<RateLimitAttribute>());
        }
    }

    [Fact]
    public void Controller_requires_authentication() =>
        Assert.Contains(
            Controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.GetType() == typeof(AuthorizeAttribute)
        );

    [Theory]
    [InlineData(nameof(PlatformBookingPagesController.List))]
    [InlineData(nameof(PlatformBookingPagesController.Get))]
    [InlineData(nameof(PlatformBookingPagesController.Create))]
    [InlineData(nameof(PlatformBookingPagesController.Update))]
    [InlineData(nameof(PlatformBookingPagesController.Rules))]
    [InlineData(nameof(PlatformBookingPagesController.Fields))]
    [InlineData(nameof(PlatformBookingPagesController.Consent))]
    [InlineData(nameof(PlatformBookingPagesController.Hosts))]
    [InlineData(nameof(PlatformBookingPagesController.AddHost))]
    [InlineData(nameof(PlatformBookingPagesController.UpdateHost))]
    [InlineData(nameof(PlatformBookingPagesController.RemoveHost))]
    [InlineData(nameof(PlatformBookingPagesController.PreviewHandover))]
    [InlineData(nameof(PlatformBookingPagesController.PauseHost))]
    [InlineData(nameof(PlatformBookingPagesController.ResumeHost))]
    [InlineData(nameof(PlatformBookingPagesController.HostAvailability))]
    [InlineData(nameof(PlatformBookingPagesController.ChangeHostAvailability))]
    [InlineData(nameof(PlatformBookingPagesController.HostSchedule))]
    [InlineData(nameof(PlatformBookingPagesController.HandoverSettings))]
    [InlineData(nameof(PlatformBookingPagesController.ChangeHandoverSettings))]
    [InlineData(nameof(PlatformBookingPagesController.HeardAboutOptions))]
    [InlineData(nameof(PlatformBookingPagesController.Activate))]
    [InlineData(nameof(PlatformBookingPagesController.Deactivate))]
    public void Page_configuration_requires_demos_manage(string action) =>
        Assert.Equal([PlatformPermissions.DemosManage], Permissions(action));

    // Con datos del prospecto (lista) y agregados (resumen): lectura separada de la configuración.
    [Theory]
    [InlineData(nameof(PlatformBookingPagesController.Bookings))]
    [InlineData(nameof(PlatformBookingPagesController.Summary))]
    [InlineData(nameof(PlatformBookingPagesController.Directory))]
    public void Bookings_list_requires_demos_bookings_read(string action) =>
        Assert.Equal([PlatformPermissions.DemosBookingsRead], Permissions(action));

    // V2-F7-L07: el anfitrión ve las suyas sin leer todas las reservas.
    [Fact]
    public void My_demos_requires_demos_host() =>
        Assert.Equal([PlatformPermissions.DemosHost], Permissions(nameof(PlatformBookingPagesController.MyDemos)));

    [Theory]
    [InlineData(nameof(PlatformBookingPagesController.CancelBooking))]
    [InlineData(nameof(PlatformBookingPagesController.RescheduleBooking))]
    [InlineData(nameof(PlatformBookingPagesController.ReassignBooking))]
    [InlineData(nameof(PlatformBookingPagesController.ReassignCandidates))]
    [InlineData(nameof(PlatformBookingPagesController.Outcome))]
    public void Booking_actions_require_demos_bookings_manage(string action) =>
        Assert.Equal([PlatformPermissions.DemosBookingsManage], Permissions(action));

    // V2-F7: quitar, pausar, reasignar y cambiar los ajustes del traspaso piden haber confirmado la contraseña hace poco.
    [Theory]
    [InlineData(nameof(PlatformBookingPagesController.RemoveHost))]
    [InlineData(nameof(PlatformBookingPagesController.PauseHost))]
    [InlineData(nameof(PlatformBookingPagesController.ReassignBooking))]
    [InlineData(nameof(PlatformBookingPagesController.ChangeHandoverSettings))]
    public void Disruptive_host_actions_require_recent_authentication(string action) =>
        Assert.NotNull(
            Actions().Single(m => m.Name == action).GetCustomAttribute<RequireRecentAuthenticationAttribute>()
        );

    // Toda escritura de plataforma pide contraseña reciente; la vista previa del traspaso solo lee.
    [Fact]
    public void Every_platform_write_requires_recent_authentication()
    {
        var writes = Actions()
            .Where(m =>
                m.GetCustomAttributes<HttpMethodAttribute>().Any(a => a is HttpPostAttribute or HttpPutAttribute)
            )
            .Where(m => m.Name != nameof(PlatformBookingPagesController.PreviewHandover))
            .ToList();

        Assert.Equal(22, writes.Count);
        Assert.All(
            writes,
            m => Assert.Equal(10, m.GetCustomAttribute<RequireRecentAuthenticationAttribute>()?.Minutes)
        );
    }

    [Fact]
    public void Summary_response_has_no_prospect_data()
    {
        var properties = typeof(PublicBookingSummaryResponse).GetProperties().Select(p => p.Name).ToArray();

        Assert.Equal(["Total", "ByStatus", "ByHeardAbout", "BySource", "ByUtmSource"], properties);
    }

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        Controller
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(Actions().Single(m => m.Name == action).GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    [Fact]
    public void Errors_map_to_stable_statuses()
    {
        Assert.Equal(
            StatusCodes.Status404NotFound,
            PlatformBookingPagesController.StatusOf(BookingPageErrors.NotFound)
        );
        Assert.Equal(
            StatusCodes.Status404NotFound,
            PlatformBookingPagesController.StatusOf(PublicBookingErrors.NotFound)
        );
        Assert.Equal(
            StatusCodes.Status409Conflict,
            PlatformBookingPagesController.StatusOf(BookingPageErrors.SlugTaken)
        );
        Assert.Equal(
            StatusCodes.Status409Conflict,
            PlatformBookingPagesController.StatusOf(PublicBookingErrors.NotFinishedYet)
        );
        Assert.Equal(
            StatusCodes.Status409Conflict,
            PlatformBookingPagesController.StatusOf(BookingPageErrors.StaleVersion)
        );
        Assert.Equal(
            StatusCodes.Status404NotFound,
            PlatformBookingPagesController.StatusOf(BookingPageErrors.HostNotOnPage)
        );
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            PlatformBookingPagesController.StatusOf(BookingPageErrors.TenantNotAllowed)
        );
        Assert.Equal(
            StatusCodes.Status400BadRequest,
            PlatformBookingPagesController.StatusOf(BookingPageErrors.NoActiveHost)
        );
    }
}
