using BuildingBlocks.Authorization;
using TaxVision.Auth.Domain.Roles;
using Xunit;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>CAT-F0.6. Un permiso reservado se vende en la pantalla de roles sin gatear nada: solo se
/// toleran los de Client Forms cuyo endpoint todavía no existe. Cuando el endpoint exista, se libera.</summary>
public sealed class ReservedPermissionsFitnessTests
{
    [Fact]
    public void Only_client_form_permissions_without_an_endpoint_are_reserved()
    {
        // export (P-12), apply_profile (P-13) y library (P-OPS-15, consola) ya tienen endpoint y quedaron liberados.
        // notification.email.send queda retirado: el envío ad hoc pasó a ser solo de servicios internos.
        string[] approved =
        [
            NotificationPermissions.EmailSend,
            // Sin endpoints desde V2-F0-L03; lo reemplazan los permisos platform.*.
            PermissionCatalog.OnboardingAdminManage,
            // Sin endpoints desde V2-F6-L02; los reemplazan los permisos platform.*.
            PaymentAppPermissions.AdminCrossTenant,
            PaymentAppPermissions.SaaSPaymentRefund,
            PaymentClientPermissions.AdminCrossTenant,
            GrowthPermissions.CodesActivate,
            // Sin endpoints desde V2-F6-L01; los reemplazan los permisos platform.*.
            SubscriptionPermissions.AdminCrossTenant,
            SubscriptionPermissions.CatalogManage,
            SubscriptionPermissions.Reactivate,
            SubscriptionPermissions.Renew,
            SubscriptionPermissions.Suspend,
            // Sin endpoint desde V2-F8-L13; lo reemplaza platform.email.providers.manage.
            PostmasterPermissions.ProvidersWrite,
            // Sin endpoints desde F9; lo reemplazan platform.legal.dmca.read y .manage.
            CloudStoragePermissions.DmcaManage,
        ];
        var reserved = PermissionCatalog
            .All.Where(definition => definition.IsReserved)
            .Select(definition => definition.Code)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(approved.Order(StringComparer.Ordinal), reserved);
    }
}
