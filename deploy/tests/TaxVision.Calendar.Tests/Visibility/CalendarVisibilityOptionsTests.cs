using TaxVision.Calendar.Application.Appointments.Abstractions;
using Xunit;

namespace TaxVision.Calendar.Tests.Visibility;

// F0-01 (SP-01): sin configuración, cada empleado ve solo los clientes que tiene asignados.
public sealed class CalendarVisibilityOptionsTests
{
    [Fact]
    public void Assignment_filter_is_on_without_configuration()
    {
        Assert.True(new CalendarVisibilityOptions().Enabled);
    }
}
