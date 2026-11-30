using BuildingBlocks.Authorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Authorization;

/// <summary>
/// Permisos exentos del gate de módulo. Email activity es transversal: incluye el correo del sistema que la
/// oficina recibe aunque no tenga Integrated Email, así que su lectura no exige el módulo <c>email</c>.
/// </summary>
public sealed class PermissionModuleMapExemptionsTests
{
    [Fact]
    public void Email_activity_read_is_exempt()
    {
        Assert.Contains(PostmasterPermissions.MessagesRead, PermissionModuleMap.Exempt);
        Assert.Null(PermissionModuleMap.ModuleFor(PostmasterPermissions.MessagesRead));
    }

    [Theory]
    [InlineData("postmaster.messages.send")]
    [InlineData("connectors.accounts.write")]
    [InlineData("correspondence.read")]
    public void The_rest_of_email_stays_in_the_module(string permission) =>
        Assert.Equal("email", PermissionModuleMap.ModuleFor(permission));

    [Fact]
    public void The_previous_exemptions_stay()
    {
        Assert.Contains(CommunicationPermissions.NotificationRead, PermissionModuleMap.Exempt);
        Assert.Contains(CommunicationPermissions.SupportOpen, PermissionModuleMap.Exempt);
        Assert.Contains(CommunicationPermissions.SupportAgent, PermissionModuleMap.Exempt);
    }
}
