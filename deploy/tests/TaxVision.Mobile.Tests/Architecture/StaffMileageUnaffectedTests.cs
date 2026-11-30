using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Mobile.Api.Controllers;
using TaxVision.Mobile.Application.Access;

namespace TaxVision.Mobile.Tests.Architecture;

/// <summary>
/// Solo los controladores del cliente exigen la app (<c>client_mobile</c>) y pasan por la puerta; los del staff dependen
/// de <c>module.mileage</c> y no cambian.
/// </summary>
public sealed class StaffMileageUnaffectedTests
{
    [Theory]
    [InlineData(typeof(TripsController))]
    [InlineData(typeof(VehiclesController))]
    [InlineData(typeof(MobileStatisticsController))]
    public void Client_controllers_require_the_client_mobile_app_and_use_the_gate(Type controller)
    {
        var declared = controller.GetCustomAttribute<AllowApplicationsAttribute>();

        Assert.NotNull(declared);
        Assert.Equal([AccessApplication.ClientMobile], declared.Applications);
        Assert.Contains(UsesGate(controller), x => x);
    }

    [Theory]
    [InlineData(typeof(StaffMileageController))]
    [InlineData(typeof(MileageConfigurationController))]
    public void Staff_controllers_do_not_check_the_app(Type controller)
    {
        Assert.Null(controller.GetCustomAttribute<AllowApplicationsAttribute>());
        Assert.DoesNotContain(
            controller.GetMethods(),
            m => m.GetCustomAttribute<AllowApplicationsAttribute>() is not null
        );
        Assert.DoesNotContain(UsesGate(controller), x => x);
    }

    private static IEnumerable<bool> UsesGate(Type controller) =>
        controller
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType == typeof(MobileAppAccessGate));
}
