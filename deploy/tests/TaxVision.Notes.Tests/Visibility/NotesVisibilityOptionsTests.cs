using TaxVision.Notes.Application.Notes;
using Xunit;

namespace TaxVision.Notes.Tests.Visibility;

// F0-01 (SP-01): sin configuración, cada empleado ve solo los clientes que tiene asignados.
public sealed class NotesVisibilityOptionsTests
{
    [Fact]
    public void Assignment_filter_is_on_without_configuration()
    {
        Assert.True(new NotesVisibilityOptions().Enabled);
    }
}
