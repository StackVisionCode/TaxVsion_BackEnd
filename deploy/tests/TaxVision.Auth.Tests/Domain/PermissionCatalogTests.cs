using BuildingBlocks.Authorization;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// Fase A0 — cubre los metadatos del catálogo (IsAssignableByTenant, módulo) y la
/// reconciliación de los 18 permisos de Communication que antes solo existían en BD.
/// </summary>
public sealed class PermissionCatalogTests
{
    [Fact]
    public void Saas_payment_refund_is_platform_only_and_never_reaches_a_tenant_role()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.PaymentAppSaaSPaymentRefund);

        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.Equal(
            new[] { UserActorType.PlatformAdmin },
            Permission.InferAllowedActorTypes(false, definition.PlatformOnly)
        );
        Assert.DoesNotContain(
            PermissionCatalog.PaymentAppSaaSPaymentRefund,
            PermissionCatalog.SystemTenantAdminRootPermissions()
        );
        Assert.DoesNotContain(
            PermissionCatalog.PaymentAppSaaSPaymentRefund,
            PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee)
        );
    }

    // RolePermissionGuard solo lee IsAssignableByTenant: esta regla es la que impide que un TA meta
    // una permission de plataforma o peligrosa en un custom role.
    [Fact]
    public void Platform_only_and_dangerous_permissions_are_never_assignable_by_a_tenant()
    {
        var violations = PermissionCatalog
            .All.Where(d => (d.PlatformOnly || d.IsDangerous) && d.IsAssignableByTenant)
            .Select(d => d.Code)
            .ToArray();

        Assert.Empty(violations);
    }

    [Theory]
    [InlineData(PermissionCatalog.BillingView)]
    [InlineData(PermissionCatalog.BillingManage)]
    [InlineData(PermissionCatalog.SubscriptionManage)]
    [InlineData(PermissionCatalog.RolesManage)]
    public void Reserved_permissions_are_never_assignable_by_a_tenant(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.False(definition.IsAssignableByTenant);
    }

    [Theory]
    [InlineData(PermissionCatalog.CustomersView)]
    [InlineData(PermissionCatalog.CloudStorageFileUpload)]
    [InlineData(PermissionCatalog.SignatureRequestCreate)]
    public void Baseline_permissions_are_assignable_by_the_tenant(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.True(definition.IsAssignableByTenant);
    }

    /// <summary>
    /// D8 del plan único: lo que antes pedía el tier "Pro" (campañas, wallet y reuniones) lo decide su
    /// módulo. Si alguno quedara sin módulo, se concedería en cualquier oficina.
    /// </summary>
    [Theory]
    [InlineData(PermissionCatalog.CampaignsView, "campaigns")]
    [InlineData(PermissionCatalog.CampaignsManage, "campaigns")]
    [InlineData(PermissionCatalog.CampaignsSend, "campaigns")]
    [InlineData(PermissionCatalog.CampaignsSendersManage, "campaigns")]
    [InlineData(PermissionCatalog.WalletView, "wallet")]
    [InlineData(PermissionCatalog.WalletManage, "wallet")]
    [InlineData(PermissionCatalog.CommunicationMeetingCreate, "meetings")]
    [InlineData(PermissionCatalog.CommunicationMeetingJoin, "meetings")]
    [InlineData(PermissionCatalog.CommunicationMeetingHost, "meetings")]
    [InlineData(PermissionCatalog.CommunicationMeetingRecord, "meetings")]
    public void Permissions_sold_apart_are_gated_by_their_module(string code, string module)
    {
        Assert.Contains(PermissionCatalog.All, d => d.Code == code);
        Assert.Equal(module, PermissionModuleMap.ModuleFor(code));
    }

    [Fact]
    public void Communication_permissions_are_reconciled_into_the_catalog_with_the_original_guids()
    {
        // Los mismos 18 GUID que sembró la migración AddCommunicationPermissions por SQL
        // directo (2026-07-10) — deben resolver a los mismos Ids, nunca duplicarse. La capa de
        // plataforma (213–215) llegó después con sus propios GUID y se siembra por HasData.
        var originalIds = Enumerable.Range(45, 18).Select(n => new Guid($"a1000000-0000-0000-0000-{n:D12}")).ToList();
        var platformIds = Enumerable.Range(213, 3).Select(n => new Guid($"a1000000-0000-0000-0000-{n:D12}")).ToList();

        var actualIds = PermissionCatalog
            .All.Where(definition => definition.Module == "communication")
            .Select(definition => definition.Id)
            .OrderBy(id => id)
            .ToList();

        Assert.Equal(originalIds.Concat(platformIds).OrderBy(id => id), actualIds);
    }

    /// <summary>
    /// El techo (§27) decide qué puede OTORGAR un tenant a un rol propio, por módulo. Las reuniones se
    /// venden aparte (`meetings`); el resto de Communication va con `comms` o no se gatea.
    /// </summary>
    [Fact]
    public void Only_the_meeting_permissions_need_the_meetings_module()
    {
        var communication = PermissionCatalog.All.Where(definition => definition.Module == "communication").ToList();

        var meetings = communication
            .Where(definition => PermissionModuleMap.ModuleFor(definition.Code) == "meetings")
            .Select(definition => definition.Code)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            [
                PermissionCatalog.CommunicationMeetingCreate,
                PermissionCatalog.CommunicationMeetingHost,
                PermissionCatalog.CommunicationMeetingJoin,
                PermissionCatalog.CommunicationMeetingRecord,
            ],
            meetings
        );

        Assert.All(
            communication.Where(definition => !meetings.Contains(definition.Code)),
            definition => Assert.NotEqual("meetings", PermissionModuleMap.ModuleFor(definition.Code))
        );
    }

    /// <summary>
    /// Las descripciones son texto de INTERFAZ: el cajón de accesos del CRM las pinta debajo del código
    /// del permiso, y la regla del producto es que todo el copy que ve el usuario va en inglés.
    ///
    /// El test mira acentos y verbos españoles frecuentes, no traduce: basta para que una descripción
    /// nueva escrita en español no llegue a producción sin que nadie lo note, que es exactamente lo que
    /// pasó con las 194 originales.
    /// </summary>
    [Fact]
    public void Every_description_is_written_in_english()
    {
        string[] spanishVerbs =
        [
            "Ver ",
            "Gestionar",
            "Crear",
            "Consultar",
            "Enviar",
            "Eliminar",
            "Borrar",
            "Cambiar",
            "Activar",
            "Revocar",
            "Asignar",
            "Emitir",
            "Definir",
            "Abrir",
            "Iniciar",
            "Adjuntar",
            "Responder",
            "Archivar",
            "Descargar",
            "Subir",
            "Restaurar",
            "Editar",
            "Invitar",
            "Comprar",
            "del tenant",
        ];

        var offenders = PermissionCatalog
            .All.Where(definition =>
                definition.Description.Any(character => "áéíóúñ¿¡".Contains(character, StringComparison.Ordinal))
                || spanishVerbs.Any(verb => definition.Description.Contains(verb, StringComparison.OrdinalIgnoreCase))
            )
            .Select(definition => $"{definition.Code}: {definition.Description}")
            .ToList();

        Assert.True(offenders.Count == 0, "Descripciones que no están en inglés: " + string.Join(" | ", offenders));
    }

    [Fact]
    public void Employee_defaults_now_include_the_reconciled_communication_permissions()
    {
        var defaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);

        Assert.Contains(PermissionCatalog.CommunicationChatStart, defaults);
        Assert.Contains(PermissionCatalog.CommunicationMeetingJoin, defaults);
        Assert.DoesNotContain(PermissionCatalog.CommunicationSettingsManage, defaults);
        Assert.DoesNotContain(PermissionCatalog.CommunicationAnalyticsRead, defaults);
    }

    [Fact]
    public void Employee_defaults_include_the_daily_operational_catalog_inventory_and_sms_permissions()
    {
        var defaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);

        Assert.Contains(PermissionCatalog.CatalogRead, defaults);
        Assert.Contains(PermissionCatalog.CatalogWrite, defaults);
        Assert.Contains(PermissionCatalog.CatalogDelete, defaults);
        Assert.Contains(PermissionCatalog.InventoryRead, defaults);
        Assert.Contains(PermissionCatalog.InventoryWrite, defaults);
        Assert.Contains(PermissionCatalog.InventoryAdjust, defaults);
        Assert.Contains(PermissionCatalog.SmsSend, defaults);
    }

    // connect_own = conectar/administrar el buzón PERSONAL propio. Llega al empleado por defecto;
    // accounts.write NO. D-53 (CN-04): leer el buzón de la oficina ya no viene en el bundle.
    [Fact]
    public void Employee_defaults_include_connect_own_but_not_office_read_nor_accounts_write()
    {
        var defaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);

        Assert.Contains(PermissionCatalog.ConnectorsAccountsRead, defaults);
        Assert.Contains(PermissionCatalog.ConnectorsAccountsConnectOwn, defaults);
        Assert.DoesNotContain(PermissionCatalog.ConnectorsAccountsOfficeRead, defaults);
        Assert.DoesNotContain(PermissionCatalog.ConnectorsAccountsWrite, defaults);
    }

    // D-53: el buzón de la oficina se da por persona con un rol de sistema que solo trae ese permiso.
    [Fact]
    public void The_office_mailbox_role_only_reads_the_office_mailbox()
    {
        var defaults = PermissionCatalog.SystemRoleDefaults(Role.SystemOfficeMailbox);

        Assert.Equal([PermissionCatalog.ConnectorsAccountsOfficeRead], defaults);
        Assert.True(ReservedRoleNames.IsReserved(Role.SystemOfficeMailbox));
        Assert.Contains(Role.SystemOfficeMailbox, Role.TenantSystemRoleNames);
    }

    /// <summary>
    /// Facturación tenant→cliente (invoicing.*): a DIFERENCIA de billing.* (suscripción SaaS, peligroso/
    /// admin-only), es operativa — no peligrosa, asignable, y llega tanto al empleado (bundle explícito)
    /// como al TenantAdmin (bundle automático de no-peligrosos).
    /// </summary>
    [Theory]
    [InlineData(PermissionCatalog.InvoicingView)]
    [InlineData(PermissionCatalog.InvoicingManage)]
    public void Invoicing_permissions_are_operational_not_dangerous_and_reach_employee_and_admin(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);
        var employeeDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.False(definition.IsDangerous);
        Assert.True(definition.IsAssignableByTenant);
        Assert.Contains(code, employeeDefaults);
        Assert.Contains(code, tenantAdminDefaults);
    }

    [Fact]
    public void Customer_portal_defaults_never_include_moderation_or_admin_communication_permissions()
    {
        var defaults = PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal);

        Assert.Contains(PermissionCatalog.CommunicationChatStart, defaults);
        Assert.DoesNotContain(PermissionCatalog.CommunicationChatModerate, defaults);
        Assert.DoesNotContain(PermissionCatalog.CommunicationMeetingHost, defaults);
        Assert.DoesNotContain(PermissionCatalog.CommunicationSettingsManage, defaults);
    }

    /// <summary>
    /// Calendar en el portal (D-CAL-H): el cliente ve sus citas y reserva. Son del cliente, no del
    /// equipo: nunca en el bundle del empleado ni del admin.
    /// </summary>
    [Fact]
    public void Calendar_portal_permissions_are_for_the_client_only()
    {
        var portal = PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal);
        var employee = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        foreach (var code in new[] { "calendar.portal.read", "calendar.portal.book" })
        {
            var definition = PermissionCatalog.All.Single(d => d.Code == code);
            Assert.True(definition.IsCustomerPortal);
            Assert.Equal("calendar", definition.Module);
            Assert.Contains(code, portal);
            Assert.DoesNotContain(code, employee);
        }
    }

    [Fact]
    public void Growth_cross_tenant_permission_is_platform_only_and_never_in_tenant_admin_defaults()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.GrowthAdminCrossTenant);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.DoesNotContain(PermissionCatalog.GrowthAdminCrossTenant, tenantAdminDefaults);
    }

    [Fact]
    public void Platform_branding_permission_is_platform_only_and_never_in_tenant_admin_defaults()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.PlatformBrandingManage);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.Equal("branding", definition.Module);
        // Propiedad de seguridad central: solo el PlatformAdmin gestiona la marca del sistema; el
        // TenantAdmin nunca la recibe por el bundle de su rol.
        Assert.DoesNotContain(PermissionCatalog.PlatformBrandingManage, tenantAdminDefaults);
    }

    [Fact]
    public void Alert_subscriptions_allow_tenant_admin_but_are_excluded_from_admin_bundle()
    {
        // D1 (2026-10-19): un co-TenantAdmin puede recibir estos 4 permisos por asignacion
        // explicita, pero no se les otorga por defecto en el bundle del rol de sistema
        // ni en el set root del admin principal. El owner sigue recibiendo lo obligatorio
        // via TenantOwnerAudience (hardcode al TenantAdmin mas antiguo).
        var alertCodes = new[]
        {
            PermissionCatalog.NotificationsBillingAlerts,
            PermissionCatalog.NotificationsStorageAlerts,
            PermissionCatalog.NotificationsSecurityTenantAlerts,
            PermissionCatalog.NotificationsMailboxAlerts,
        };
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);
        var tenantAdminRoot = PermissionCatalog.SystemTenantAdminRootPermissions();

        foreach (var code in alertCodes)
        {
            var definition = PermissionCatalog.All.Single(d => d.Code == code);
            Assert.True(definition.ExcludeFromAdminBundle, $"{code}: ExcludeFromAdminBundle debe ser true");
            Assert.Contains(UserActorType.TenantAdmin, definition.EffectiveAllowedActorTypes);
            Assert.Contains(UserActorType.TenantEmployee, definition.EffectiveAllowedActorTypes);
            Assert.DoesNotContain(code, tenantAdminDefaults);
            Assert.DoesNotContain(code, tenantAdminRoot);
        }
    }

    [Fact]
    public void Tenant_branding_permission_stays_assignable_to_the_tenant()
    {
        // Contraparte: la marca PROPIA del tenant sí es del TenantAdmin (no PlatformOnly).
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.BrandingManage);

        Assert.False(definition.PlatformOnly);
        Assert.Equal("branding", definition.Module);
    }

    [Fact]
    public void Growth_permissions_have_unique_codes_and_ids()
    {
        var growth = PermissionCatalog
            .All.Where(definition => definition.Module is "growth" or "codes" or "referrals")
            .ToArray();

        // CAT-F0 — Fase 0 removió los permisos IsReserved del módulo growth/codes/referrals y dejó los 6
        // que un endpoint real exigía. Referidos→Wallet y Giftcards (Ola 5) suman los que ya tienen
        // endpoint: referrals.program.read y referrals.program.manage. El resto (reward.read,
        // admin.code.manage, codes.* de plataforma, antifraude…) se siembra cuando aterriza su endpoint:
        // la regla del catálogo es que un permiso declarado lo exija un endpoint (no se reserva).
        Assert.Equal(13, growth.Length);
        Assert.Equal(growth.Length, growth.Select(definition => definition.Code).Distinct().Count());
        Assert.Equal(growth.Length, growth.Select(definition => definition.Id).Distinct().Count());
    }

    // RBAC Fase 2 (RBAC_Hardening_Plan.md) — SystemTenantAdmin deja de ser un god-role dinámico.

    [Theory]
    [InlineData(PermissionCatalog.RolesManage)]
    [InlineData(PermissionCatalog.BillingView)]
    [InlineData(PermissionCatalog.BillingManage)]
    [InlineData(PermissionCatalog.SubscriptionManage)]
    [InlineData(PermissionCatalog.TenantDomainsManage)]
    [InlineData(PermissionCatalog.SignaturePlanConstraintsManage)]
    [InlineData(PermissionCatalog.CloudStorageLegalManage)]
    public void SystemTenantAdmin_does_not_include_dangerous_permissions(string dangerousCode)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == dangerousCode);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.True(definition.IsDangerous);
        Assert.DoesNotContain(dangerousCode, tenantAdminDefaults);
    }

    [Fact]
    public void SystemTenantAdmin_still_includes_a_baseline_non_dangerous_permission()
    {
        // Guardarraíl del guardarraíl: confirma que el filtro !IsDangerous no vació el set entero
        // por error — un permiso operativo normal debe seguir llegando por el bundle automático.
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.Contains(PermissionCatalog.CustomersView, tenantAdminDefaults);
        Assert.Contains(PermissionCatalog.CustomersManage, tenantAdminDefaults);
    }

    /// <summary>
    /// Las comms de doble uso están marcadas IsCustomerPortal=true pero declaran AllowedActorTypes
    /// explícito incluyendo TenantAdmin. El filtro AllowedActorTypes.Contains(TenantAdmin) de los dos
    /// sets del admin las incluye por la vía declarativa, sin el hack TenantAdminCommunicationExtras
    /// retirado. Un Owner debe poder iniciar chats, unirse a reuniones y leer sus notificaciones.
    /// </summary>
    [Theory]
    [InlineData(PermissionCatalog.CommunicationChatStart)]
    [InlineData(PermissionCatalog.CommunicationChatReply)]
    [InlineData(PermissionCatalog.CommunicationMeetingJoin)]
    [InlineData(PermissionCatalog.CommunicationScreenshotCreate)]
    [InlineData(PermissionCatalog.CommunicationNotificationRead)]
    public void SystemTenantAdmin_includes_the_dual_use_communication_permissions(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.True(definition.IsCustomerPortal);
        Assert.Contains(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.Contains(code, PermissionCatalog.SystemTenantAdminRootPermissions());
    }

    [Fact]
    public void SystemTenantAdmin_communication_bundle_stays_deduped_and_scoped()
    {
        // Guardarraíl: el .Concat no introduce duplicados, y re-agregar las de doble uso no
        // arrastra permisos portal-only genuinos (PortalFoldersView es del cliente, no del Owner).
        var defaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.Equal(defaults.Count, defaults.Distinct().Count());
        Assert.DoesNotContain(PermissionCatalog.PortalFoldersView, defaults);
    }

    // ---------- Fase A3: baseline del empleado, split de Campaigns y permisos reservados ----------

    /// <summary>
    /// El empleado recibía 403 en Notes, en la lista de plantillas de firma, al cancelar su propia
    /// solicitud, al armar un grupo de chat y en todo Campaigns — trabajo diario, no administración.
    /// </summary>
    [Theory]
    [InlineData(PermissionCatalog.NotesRead)]
    [InlineData(PermissionCatalog.NotesManage)]
    [InlineData(PermissionCatalog.SignatureRequestCancel)]
    [InlineData(PermissionCatalog.CommunicationGroupCreate)]
    [InlineData(PermissionCatalog.CampaignsView)]
    [InlineData(PermissionCatalog.CampaignsManage)]
    [InlineData(PermissionCatalog.CampaignsSend)]
    public void Employee_defaults_include_the_daily_work_that_used_to_return_403(string code)
    {
        Assert.Contains(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
    }

    /// <summary>Lo que sigue siendo administrativo no entra al bundle del empleado.</summary>
    [Theory]
    [InlineData(PermissionCatalog.CampaignsSendersManage)]
    [InlineData(PermissionCatalog.InvoicingIssuerManage)]
    [InlineData(PermissionCatalog.InvoicingStatusOverride)]
    // Información del negocio (totales de facturación, referidos, saldo): el owner decide quién la ve.
    [InlineData(PermissionCatalog.InvoicingSummaryView)]
    [InlineData(PermissionCatalog.GrowthReferralsOwnRead)]
    [InlineData(PermissionCatalog.GrowthReferralsRewardRead)]
    [InlineData(PermissionCatalog.WalletView)]
    [InlineData(PermissionCatalog.NotesViewAll)]
    public void Employee_defaults_stay_out_of_the_administrative_permissions(string code)
    {
        var employeeDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        Assert.DoesNotContain(code, employeeDefaults);
        // Y el admin raíz sí las tiene: separar no es quitarle nada a nadie.
        Assert.Contains(code, PermissionCatalog.SystemTenantAdminRootPermissions());
    }

    [Fact]
    public void The_four_campaigns_permissions_share_the_module()
    {
        string[] codes =
        [
            PermissionCatalog.CampaignsView,
            PermissionCatalog.CampaignsManage,
            PermissionCatalog.CampaignsSend,
            PermissionCatalog.CampaignsSendersManage,
        ];

        foreach (var code in codes)
        {
            var definition = PermissionCatalog.All.Single(d => d.Code == code);
            Assert.Equal("campaigns", definition.Module);
            Assert.True(definition.IsAssignableByTenant);
            Assert.False(definition.IsDangerous);
        }
    }

    /// <summary>
    /// §R.6: el permiso que el administrador reconoce en el cajón de accesos del cliente entra al
    /// bundle del rol de portal. Sin esto, aplicarlo en las rutas de llamada dejaría sin llamadas a
    /// todos los clientes que ya existen.
    /// </summary>
    [Fact]
    public void Portal_calls_use_is_in_the_customer_portal_bundle()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.PortalCallsUse);

        Assert.True(definition.IsCustomerPortal);
        Assert.False(definition.IsReserved);
        Assert.Contains(
            PermissionCatalog.PortalCallsUse,
            PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal)
        );
    }

    /// <summary>Está en el rol (la oficina puede permitirlo cliente por cliente) pero nace bloqueado.</summary>
    [Fact]
    public void Portal_recordings_view_is_in_the_portal_role_and_starts_denied()
    {
        Assert.Contains(
            PermissionCatalog.PortalRecordingsView,
            PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal)
        );
        Assert.Equal(
            [PermissionCatalog.PortalRecordingsView],
            PermissionCatalog.InitialDeniesFor(UserActorType.CustomerPortal)
        );
        Assert.Empty(PermissionCatalog.InitialDeniesFor(UserActorType.TenantEmployee));
    }

    [Theory]
    [InlineData(PermissionCatalog.FinancialImport)]
    [InlineData(PermissionCatalog.FinancialView)]
    public void Financial_insights_is_a_normal_module_for_staff(string code)
    {
        // Módulo normal: el admin y el empleado lo reciben; el plan (gate de módulo) decide si se ve.
        var definition = PermissionCatalog.All.Single(item => item.Code == code);

        Assert.False(definition.ExcludeFromAdminBundle);
        Assert.Equal("financial_insights", definition.GatedModule);
        Assert.Contains(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.Contains(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.Contains(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
    }

    [Fact]
    public void Financial_portal_import_can_be_disabled_per_client_without_granting_it_to_staff()
    {
        var code = PermissionCatalog.FinancialPortalImport;
        var definition = PermissionCatalog.All.Single(item => item.Code == code);

        Assert.True(definition.IsCustomerPortal);
        Assert.True(definition.IsAssignableByTenant);
        Assert.Equal("financial_insights", definition.GatedModule);
        Assert.Contains(code, PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
        Assert.DoesNotContain(code, PermissionCatalog.SystemTenantAdminRootPermissions());
    }

    /// <summary>
    /// Fitness: un permiso reservado no protege nada todavía, así que no puede ser asignable ni
    /// aparecer en ningún bundle. Si alguien marca uno como reservado y se olvida del otro flag,
    /// esto falla.
    /// </summary>
    [Fact]
    public void A_reserved_permission_is_never_assignable_and_never_in_a_bundle()
    {
        var reserved = PermissionCatalog.All.Where(d => d.IsReserved).Select(d => d.Code).ToArray();

        Assert.All(
            reserved,
            code =>
                Assert.False(
                    PermissionCatalog.All.Single(d => d.Code == code).IsAssignableByTenant,
                    $"{code} está reservado pero sigue siendo asignable por el tenant."
                )
        );

        string[] bundles = [Role.SystemTenantAdmin, Role.SystemEmployee, Role.SystemCustomerPortal];
        foreach (var bundle in bundles)
        {
            var defaults = PermissionCatalog.SystemRoleDefaults(bundle);
            foreach (var code in reserved)
                Assert.DoesNotContain(code, defaults);
        }

        foreach (var code in reserved)
            Assert.DoesNotContain(code, PermissionCatalog.SystemTenantAdminRootPermissions());
    }

    /// <summary>Work Profile: ver el trabajo de otros es supervisión del admin; el empleado lo recibe por rol.</summary>
    [Fact]
    public void Users_work_view_is_a_staff_permission_in_the_admin_bundle_but_not_the_employee_one()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == UserManagementPermissions.UsersWorkView);

        Assert.Equal("users.work.view", PermissionCatalog.UsersWorkView);
        Assert.Equal("users", definition.Module);
        Assert.Equal("View team members' work and activity", definition.Description);
        Assert.True(definition.IsAssignableByTenant);
        Assert.False(definition.IsCustomerPortal);
        Assert.False(definition.PlatformOnly);
        Assert.False(definition.IsDangerous);
        Assert.False(definition.IsReserved);
        Assert.Null(definition.GatedModule);
        Assert.Equal(
            new[] { UserActorType.TenantAdmin, UserActorType.TenantEmployee },
            definition.EffectiveAllowedActorTypes
        );
        Assert.Contains(PermissionCatalog.UsersWorkView, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.Contains(PermissionCatalog.UsersWorkView, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.DoesNotContain(
            PermissionCatalog.UsersWorkView,
            PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee)
        );
    }

    // Códigos y GUID fijos del catálogo v2 (§0.5, filas 1–13).
    [Theory]
    [InlineData("platform.config.read", "3fcb4b70-f79a-4ffc-a71b-9592244ececa")]
    [InlineData("platform.quota_policy.manage", "2a438f2a-3172-4442-bbce-14ab261db1d4")]
    [InlineData("platform.applications.access.manage", "e427f474-114d-4fce-bf3f-3f8cfe53b312")]
    [InlineData("platform.tenants.channels.manage", "23eb7164-3ac5-4727-95d2-5341edc5fe85")]
    [InlineData("platform.security.session_policy.manage", "09c9c31a-e2f9-4909-b4a3-cc3052800e04")]
    [InlineData("platform.terms.publish", "2cc9d354-d76f-4970-b440-6663d3e1ec74")]
    [InlineData("platform.wallet.pricing.publish", "4dfc3c3b-18c1-402b-a946-a04e9ff35ab3")]
    [InlineData("platform.demos.manage", "89fb1806-dc3f-4287-aa16-2b8dc835698d")]
    [InlineData("platform.demos.bookings.read", "a5ea88f7-f530-4958-8e82-2f9a9b04393e")]
    [InlineData("platform.demos.bookings.manage", "d755df98-8d89-40a3-9903-f4cb5455eb3a")]
    [InlineData("platform.operations.repair", "65304a98-4082-47b0-b802-c47fd7a878c1")]
    [InlineData("platform.onboarding.manage", "9476c36e-9cfc-48d0-b792-5b84ebd65788")]
    [InlineData("platform.onboarding.refund", "5d5428b3-82da-4138-9b1b-a5b4960e55ce")]
    public void Platform_policy_and_repair_permissions_exist_as_platform_only(string code, string id)
    {
        var definition = Assert.Single(PermissionCatalog.All, d => d.Code == code);

        Assert.Equal(new Guid(id), definition.Id);
        Assert.Equal("platform", definition.Module);
        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.False(definition.IsReserved);
        Assert.Equal(new[] { UserActorType.PlatformAdmin }, definition.EffectiveAllowedActorTypes);
        Assert.False(PermissionModuleMap.IsModuleGated(code));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.DoesNotContain(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.DoesNotContain(code, PermissionCatalog.DefaultsFor(UserActorType.PlatformAdmin));
    }

    // DV2-18: revelar identificadores fiscales es solo de la oficina, nunca del operador.
    [Theory]
    [InlineData(PermissionCatalog.CustomersFiscalProfileReveal)]
    [InlineData(PermissionCatalog.FormSubmissionsReveal)]
    public void Reveal_permissions_exclude_platform_admin(string code)
    {
        var definition = Assert.Single(PermissionCatalog.All, d => d.Code == code);

        Assert.Equal(
            new[] { UserActorType.TenantEmployee, UserActorType.TenantAdmin },
            definition.EffectiveAllowedActorTypes
        );
    }

    // DV2-23b: exportar el directorio de clientes es solo del TenantAdmin raíz; nunca rol custom, empleado ni operador.
    [Fact]
    public void Directory_export_is_tenant_admin_only() =>
        AssertTenantAdminOnlyExport(
            CustomersPermissions.DirectoryExport,
            "9b55d8c9-fc50-47c0-a6e4-ecc71e693465",
            "customers"
        );

    // DV2-23b: el ZIP de PDF firmados sigue la misma regla.
    [Fact]
    public void Document_export_is_tenant_admin_only() =>
        AssertTenantAdminOnlyExport(
            SignaturePermissions.DocumentExport,
            "7bef3313-e864-468f-9d8c-11978a5a4883",
            "signatures"
        );

    // V2-F5-L12: el ZIP con todos los archivos de la oficina, igual.
    [Fact]
    public void Office_files_export_is_tenant_admin_only() =>
        AssertTenantAdminOnlyExport(
            CloudStoragePermissions.OfficeExport,
            "3c1f7a52-8e4d-4b6a-9f21-5d0e8c7b6a14",
            "documents"
        );

    private static void AssertTenantAdminOnlyExport(string code, string id, string gatedModule)
    {
        var definition = Assert.Single(PermissionCatalog.All, d => d.Code == code);

        Assert.Equal(new Guid(id), definition.Id);
        Assert.True(definition.IsDangerous);
        Assert.False(definition.IsAssignableByTenant);
        Assert.False(definition.IsCustomerPortal);
        Assert.False(definition.PlatformOnly);
        Assert.False(definition.IsReserved);
        Assert.Equal(new[] { UserActorType.TenantAdmin }, definition.EffectiveAllowedActorTypes);
        Assert.Equal(gatedModule, definition.GatedModule);
        Assert.Contains(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemPlatformOwner));
    }

    // Sin endpoints desde V2-F0-L03: reservado, no se borra porque hay RolePermissions que lo referencian.
    [Fact]
    public void Onboarding_admin_manage_is_reserved()
    {
        var definition = Assert.Single(PermissionCatalog.All, d => d.Code == PermissionCatalog.OnboardingAdminManage);

        Assert.True(definition.IsReserved);
        Assert.False(definition.IsAssignableByTenant);
        Assert.True(definition.PlatformOnly);
    }

    [Fact]
    public void The_catalog_has_no_duplicate_codes_or_ids()
    {
        var codes = PermissionCatalog.All.Select(d => d.Code).ToArray();
        var ids = PermissionCatalog.All.Select(d => d.Id).ToArray();

        Assert.Equal(codes.Length, codes.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    // El DMCA y las tarifas de coste son de la plataforma: nunca llegan a un rol de oficina.
    [Theory]
    [InlineData(PermissionCatalog.PlatformLegalDmcaRead)]
    [InlineData(PermissionCatalog.PlatformLegalDmcaManage)]
    [InlineData(PermissionCatalog.PlatformCostRatesManage)]
    [InlineData(PermissionCatalog.PlatformBillingProvidersManage)]
    [InlineData(PermissionCatalog.PlatformSmsProvidersManage)]
    [InlineData(PermissionCatalog.PlatformConnectorsProvidersManage)]
    [InlineData(PermissionCatalog.PlatformStorageProvidersManage)]
    [InlineData(PermissionCatalog.PlatformMileageRatesManage)]
    [InlineData(PermissionCatalog.PlatformPromotionsDiscountsApprove)]
    [InlineData(PermissionCatalog.CloudStorageDmcaManage)]
    public void Platform_legal_and_cost_permissions_never_reach_a_tenant_role(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.Equal(
            new[] { UserActorType.PlatformAdmin },
            Permission.InferAllowedActorTypes(false, definition.PlatformOnly)
        );
        Assert.DoesNotContain(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
    }

    [Fact]
    public void Old_dmca_permission_is_reserved_after_moving_to_platform_legal()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.CloudStorageDmcaManage);

        Assert.True(definition.IsReserved);
    }

    /// <summary>
    /// Regresión de §R.7: separar el DMCA no le quita al admin raíz el legal hold que ya tenía
    /// (retener evidencia de un litigio propio sigue siendo un caso de uso del tenant), ni le
    /// devuelve el permiso al bundle de creación de roles custom.
    /// </summary>
    [Fact]
    public void LegalManage_stays_with_the_tenant_root_admin_after_splitting_the_dmca()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.CloudStorageLegalManage);

        Assert.False(definition.PlatformOnly);
        Assert.True(definition.IsDangerous);
        Assert.False(definition.IsAssignableByTenant);
        Assert.Contains(
            PermissionCatalog.CloudStorageLegalManage,
            PermissionCatalog.SystemTenantAdminRootPermissions()
        );
    }

    [Fact]
    public void DmcaCounterNotice_is_deliberately_not_dangerous_despite_looking_like_a_legal_permission()
    {
        // Desviación deliberada del plan original (ver comentario junto a la definición en
        // PermissionCatalog): a diferencia de CloudStorageLegalManage (equipo legal de
        // plataforma), este permiso es la respuesta legal del propio tenant a un takedown
        // recibido sobre SU archivo — con plazos reales de 17 U.S.C. §512(g). Marcarlo
        // IsDangerous dejaría a cualquier oficina sin poder auto-defenderse sin depender de
        // PlatformAdmin.
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.CloudStorageDmcaCounterNotice);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.False(definition.IsDangerous);
        Assert.Contains(PermissionCatalog.CloudStorageDmcaCounterNotice, tenantAdminDefaults);
    }

    // verbo≠permiso: la purga de correspondencia y el legal hold de firma dejaron de vivir bajo un
    // permiso de lectura. Ambos son gestión admin-only: llegan a TenantAdmin por el bundle automático
    // pero NO al empleado (no están en la lista explícita de SystemEmployee).
    [Theory]
    [InlineData(PermissionCatalog.CorrespondenceManage)]
    [InlineData(PermissionCatalog.SignatureLegalManage)]
    [InlineData(PermissionCatalog.CustomersImport)]
    [InlineData(PermissionCatalog.FinancialMovementsEdit)]
    [InlineData(PermissionCatalog.FinancialMovementsEditAmounts)]
    [InlineData(PermissionCatalog.FinancialMovementsExport)]
    public void Management_permissions_reach_tenant_admin_but_not_employees_by_default(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);
        var employeeDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);

        Assert.False(definition.IsDangerous);
        Assert.False(definition.PlatformOnly);
        Assert.Contains(code, tenantAdminDefaults);
        Assert.DoesNotContain(code, employeeDefaults);
    }

    // Corregir movimientos: del módulo Financial Insights y concedibles con un rol personalizado.
    [Theory]
    [InlineData(PermissionCatalog.FinancialMovementsEdit, "financial.movements.edit")]
    [InlineData(PermissionCatalog.FinancialMovementsEditAmounts, "financial.movements.edit_amounts")]
    [InlineData(PermissionCatalog.FinancialMovementsExport, "financial.movements.export")]
    public void Movement_edit_permissions_belong_to_financial_insights_and_fit_a_custom_role(
        string code,
        string expected
    )
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.Equal(expected, code);
        Assert.Equal("financial_insights", definition.Module);
        Assert.Equal("financial_insights", definition.GatedModule);
        Assert.True(definition.IsAssignableByTenant);
        Assert.False(definition.IsReserved);
        Assert.False(definition.IsCustomerPortal);
    }

    // RBAC Fase 8 (RBAC_Hardening_Plan.md) — migración de [Authorize(Roles=...)] a
    // [HasPermission] en Subscription/Auth-Invitations/Tenant. Los TenantAdmin-only de antes
    // (subscription.plan.change, seats.manage, addons.manage) deben seguir llegando por el
    // bundle automático — la migración exige "más permisivo, no bloquea injustamente", así que
    // el caso positivo (siguen en el default) es tan importante como el negativo (PlatformOnly
    // queda afuera).

    [Theory]
    [InlineData(PermissionCatalog.SubscriptionPlanChange)]
    [InlineData(PermissionCatalog.SeatsManage)]
    [InlineData(PermissionCatalog.SeatSlotGatingManage)]
    [InlineData(PermissionCatalog.AddOnsManage)]
    public void Subscription_tenant_scoped_permissions_reach_tenant_admin_by_default(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.False(definition.PlatformOnly);
        Assert.False(definition.IsDangerous);
        Assert.Contains(code, tenantAdminDefaults);
    }

    [Theory]
    [InlineData(PermissionCatalog.SubscriptionSuspend)]
    [InlineData(PermissionCatalog.SubscriptionReactivate)]
    [InlineData(PermissionCatalog.SubscriptionRenew)]
    [InlineData(PermissionCatalog.SubscriptionAdminCrossTenant)]
    [InlineData(PermissionCatalog.TenantStatusChange)]
    [InlineData(PermissionCatalog.TenantListView)]
    public void Subscription_and_tenant_platform_only_permissions_never_reach_tenant_admin_defaults(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.DoesNotContain(code, tenantAdminDefaults);
    }

    [Fact]
    public void Fase8_permissions_have_unique_codes_and_ids()
    {
        var fase8 = PermissionCatalog
            .All.Where(definition => definition.Module is "subscription" or "seats" or "addons")
            .ToArray();

        // Siete de subscription (D13 suma catalog.manage; después, entitlements.grant_feature), dos de seats y uno de
        // addons. audit.view se reutiliza.
        Assert.Equal(10, fase8.Length);
        Assert.Equal(fase8.Length, fase8.Select(definition => definition.Code).Distinct().Count());
        Assert.Equal(fase8.Length, fase8.Select(definition => definition.Id).Distinct().Count());

        var tenantModule = PermissionCatalog.All.Where(definition => definition.Module == "tenant").ToArray();
        Assert.Equal(2, tenantModule.Length);
        Assert.Equal(tenantModule.Length, tenantModule.Select(definition => definition.Code).Distinct().Count());
    }

    /// <summary>
    /// Task Fase 3 — fija la decisión de reparto del bundle, que es lo único de este módulo que no
    /// se puede leer del propio código sin ambigüedad. <c>tasks.assign</c> SÍ entra por defecto (el
    /// flujo estrella es «preparar → revisión interna», y sin él no existe el día uno);
    /// <c>manage_all</c> y <c>templates.manage</c> NO (override de supervisión y configuración de la
    /// firma, ambos por rol explícito).
    /// </summary>
    [Fact]
    public void Employee_defaults_include_task_assign_but_never_the_supervisor_override()
    {
        var defaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);

        Assert.Contains(PermissionCatalog.TasksRead, defaults);
        Assert.Contains(PermissionCatalog.TasksWrite, defaults);
        Assert.Contains(PermissionCatalog.TasksAssign, defaults);
        Assert.DoesNotContain(PermissionCatalog.TasksManageAll, defaults);
        Assert.DoesNotContain(PermissionCatalog.TasksTemplatesManage, defaults);
    }

    /// <summary>
    /// Ningún permiso de Task llega al portal del cliente: la lista de tareas es trabajo interno de
    /// la firma. Lo que el cliente recibe sale por Notification, no por un endpoint de Task.
    ///
    /// <para>
    /// Se afirma sobre el <see cref="Permission"/> sembrado, no sobre el
    /// <see cref="PermissionCatalog.PermissionDefinition"/>: en el record del catálogo
    /// <c>AllowedActorTypes</c> es <b>null</b> cuando no se declara explícito — la inferencia corre
    /// dentro de <see cref="Permission.Seed"/>. Afirmar sobre el record medía otra cosa que la que
    /// enforza el filtro.
    /// </para>
    /// </summary>
    [Fact]
    public void Only_the_portal_task_permission_reaches_the_customer_portal()
    {
        var seeded = PermissionCatalog
            .All.Where(definition => definition.Module == "tasks")
            .Select(definition =>
                Permission.Seed(
                    definition.Id,
                    definition.Code,
                    definition.Module,
                    definition.Description,
                    definition.IsCustomerPortal,
                    isAssignableByTenant: definition.IsAssignableByTenant,
                    definition.PlatformOnly,
                    definition.AllowedActorTypes,
                    definition.IsDangerous
                )
            )
            .ToArray();

        // Solo las superficies explicitas del portal tienen al cliente como destinatario.
        var portal = Array.FindAll(seeded, permission => permission.IsCustomerPortal);
        Assert.Equal(2, portal.Length);
        Assert.Contains(portal, permission => permission.Code == TasksPermissions.PortalClientRequests);
        Assert.Contains(portal, permission => permission.Code == TasksPermissions.PortalForms);

        foreach (var permission in seeded)
        {
            if (permission.IsCustomerPortal)
                continue;

            Assert.DoesNotContain(UserActorType.CustomerPortal, permission.AllowedActorTypes);
        }

        var portalTaskDefaults = PermissionCatalog
            .SystemRoleDefaults(Role.SystemCustomerPortal)
            .Where(code => code.StartsWith("tasks.", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal([TasksPermissions.PortalClientRequests, TasksPermissions.PortalForms], portalTaskDefaults);
    }

    /// <summary>
    /// §R.7 — A1/A7 hicieron explícitos dos permisos de Signature que el empleado YA ejercia por otra
    /// vía: "My Signature" bastaba con request.create y extender el vencimiento con request.resend. Si
    /// el bundle no los trae, el día del despliegue todos los preparadores pierden las dos cosas.
    /// </summary>
    [Fact]
    public void The_employee_keeps_the_signature_work_he_could_already_do()
    {
        var employee = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);

        Assert.Contains(SignaturePermissions.PreparerManage, employee);
        Assert.Contains(SignaturePermissions.RequestExpire, employee);
    }

    // CloudStorage per-item access management (Fase 2) — dos permisos nuevos: manage_assigned
    // (delegable al preparador, acotado a sus clientes asignados) y manage_any (admin-only, no
    // delegable, mismo patrón que cloudstorage.share.manage).

    [Fact]
    public void Customer_access_manage_assigned_is_delegable_to_the_employee_but_not_in_the_default_bundle()
    {
        var definition = PermissionCatalog.All.Single(d =>
            d.Code == PermissionCatalog.CloudStorageCustomerAccessManageAssigned
        );
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);
        var employeeDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        var portalDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal);

        Assert.Equal("cloudstorage", definition.Module);
        Assert.True(definition.IsAssignableByTenant);
        Assert.False(definition.IsDangerous);
        Assert.False(definition.PlatformOnly);
        Assert.False(definition.IsReserved);
        Assert.False(definition.IsCustomerPortal);
        Assert.Equal(new[] { UserActorType.TenantAdmin, UserActorType.TenantEmployee }, definition.AllowedActorTypes);
        // El admin raíz lo recibe por el bundle automático; el empleado se lo da el admin con un rol
        // custom cuando corresponde (no viene por defecto, mismo criterio que CustomersImport o
        // CorrespondenceManage).
        Assert.Contains(PermissionCatalog.CloudStorageCustomerAccessManageAssigned, tenantAdminDefaults);
        Assert.DoesNotContain(PermissionCatalog.CloudStorageCustomerAccessManageAssigned, employeeDefaults);
        Assert.DoesNotContain(PermissionCatalog.CloudStorageCustomerAccessManageAssigned, portalDefaults);
    }

    [Fact]
    public void Customer_access_manage_any_is_tenant_admin_only_and_never_delegable()
    {
        var definition = PermissionCatalog.All.Single(d =>
            d.Code == PermissionCatalog.CloudStorageCustomerAccessManageAny
        );
        var tenantAdminDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);
        var employeeDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        var portalDefaults = PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal);

        Assert.Equal("cloudstorage", definition.Module);
        // Mismo patrón que CloudStorageShareManage: no delegable a un rol custom; solo llega al rol
        // de sistema Tenant Admin por SystemRoleDefaults.
        Assert.False(definition.IsAssignableByTenant);
        Assert.False(definition.IsDangerous);
        Assert.False(definition.PlatformOnly);
        Assert.False(definition.IsReserved);
        // PlatformAdmin se incluye para soporte sobre un tenant (mismo criterio que NotesViewAll).
        Assert.Equal(new[] { UserActorType.TenantAdmin, UserActorType.PlatformAdmin }, definition.AllowedActorTypes);
        Assert.Contains(PermissionCatalog.CloudStorageCustomerAccessManageAny, tenantAdminDefaults);
        Assert.DoesNotContain(PermissionCatalog.CloudStorageCustomerAccessManageAny, employeeDefaults);
        Assert.DoesNotContain(PermissionCatalog.CloudStorageCustomerAccessManageAny, portalDefaults);
    }

    [Theory]
    [InlineData(PermissionCatalog.CloudStorageCustomerAccessManageAssigned)]
    [InlineData(PermissionCatalog.CloudStorageCustomerAccessManageAny)]
    public void Customer_access_permissions_are_gated_by_the_documents_module(string code)
    {
        // Guardarraíl del gate: todos los cloudstorage.* caen bajo el módulo "documents" (ver
        // PermissionModuleMap). Si el prefijo cambia por error, el gate pararía de aplicarles el techo.
        Assert.Equal("documents", PermissionModuleMap.ModuleFor(code));
        Assert.True(PermissionModuleMap.IsModuleGated(code));
    }

    [Fact]
    public void Client_form_permissions_have_stable_unique_metadata()
    {
        string[] codes =
        [
            TasksPermissions.FormTemplatesRead,
            TasksPermissions.FormTemplatesManage,
            TasksPermissions.FormTemplatesPublish,
            TasksPermissions.FormRequestsRead,
            TasksPermissions.FormRequestsManage,
            TasksPermissions.FormRequestsReview,
            TasksPermissions.FormRequestsExport,
            TasksPermissions.FormRequestsApplyProfile,
            TasksPermissions.FormSubmissionsReveal,
            TasksPermissions.FormsLibraryManage,
            TasksPermissions.FormsPlatformManage,
            TasksPermissions.PortalForms,
            TasksPermissions.FormTemplatesConfigureActions,
            TasksPermissions.FormRequestsSendExternal,
            TasksPermissions.FormIntakeLinksManage,
            TasksPermissions.FormConsentsManage,
        ];

        var definitions = PermissionCatalog.All.Where(definition => codes.Contains(definition.Code)).ToArray();

        Assert.Equal(16, definitions.Length);
        Assert.Equal(16, definitions.Select(definition => definition.Id).Distinct().Count());
        Assert.All(
            definitions,
            definition =>
            {
                Assert.Equal("tasks", definition.Module);
                Assert.Equal("planner", definition.GatedModule);
                Assert.False(string.IsNullOrWhiteSpace(definition.Description));
                Assert.EndsWith(".", definition.Description);
                Assert.False(definition.IsDangerous);
            }
        );

        string[] activeCodes =
        [
            TasksPermissions.FormTemplatesRead,
            TasksPermissions.FormTemplatesManage,
            TasksPermissions.FormTemplatesPublish,
            TasksPermissions.FormRequestsManage,
            TasksPermissions.FormsPlatformManage,
            TasksPermissions.PortalForms,
            TasksPermissions.FormRequestsRead,
            TasksPermissions.FormRequestsReview,
            TasksPermissions.FormSubmissionsReveal,
            TasksPermissions.FormRequestsSendExternal,
            TasksPermissions.FormIntakeLinksManage,
            TasksPermissions.FormConsentsManage,
            TasksPermissions.FormTemplatesConfigureActions,
            TasksPermissions.FormRequestsExport,
            TasksPermissions.FormRequestsApplyProfile,
            TasksPermissions.FormsLibraryManage,
        ];
        Assert.Equal(
            activeCodes.Order(),
            definitions.Where(item => !item.IsReserved).Select(item => item.Code).Order()
        );
        Assert.Equal(0, definitions.Count(item => item.IsReserved));
    }

    [Fact]
    public void Client_form_employee_bundle_only_contains_enforced_operational_permissions()
    {
        var employee = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        string[] operational =
        [
            TasksPermissions.FormTemplatesRead,
            TasksPermissions.FormTemplatesManage,
            TasksPermissions.FormTemplatesPublish,
            TasksPermissions.FormRequestsManage,
        ];

        Assert.All(operational, code => Assert.Contains(code, employee));
        Assert.DoesNotContain(TasksPermissions.FormRequestsExport, employee);
        Assert.DoesNotContain(TasksPermissions.FormRequestsApplyProfile, employee);
        Assert.DoesNotContain(TasksPermissions.FormSubmissionsReveal, employee);
        Assert.DoesNotContain(TasksPermissions.FormTemplatesConfigureActions, employee);
        Assert.DoesNotContain(TasksPermissions.FormIntakeLinksManage, employee);
        Assert.DoesNotContain(TasksPermissions.FormConsentsManage, employee);
    }

    [Fact]
    public void Client_form_platform_permissions_never_reach_tenant_bundles()
    {
        string[] platformCodes = [TasksPermissions.FormsLibraryManage, TasksPermissions.FormsPlatformManage];
        string[] tenantRoles = [Role.SystemTenantAdmin, Role.SystemEmployee, Role.SystemCustomerPortal];

        foreach (var code in platformCodes)
        {
            var definition = PermissionCatalog.All.Single(item => item.Code == code);
            Assert.True(definition.PlatformOnly);
            Assert.False(definition.IsAssignableByTenant);
            Assert.All(tenantRoles, role => Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(role)));
            Assert.DoesNotContain(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        }
    }

    [Fact]
    public void Client_form_portal_permission_only_reaches_customer_portal()
    {
        var portal = PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal);
        var employee = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        var tenantAdmin = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);

        Assert.Contains(TasksPermissions.PortalForms, portal);
        Assert.DoesNotContain(TasksPermissions.PortalForms, employee);
        Assert.DoesNotContain(TasksPermissions.PortalForms, tenantAdmin);
    }

    [Fact]
    public void Tenant_admin_receives_active_staff_permissions_but_not_reserved_ones()
    {
        var tenantAdmin = PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin);
        var staffDefinitions = PermissionCatalog.All.Where(definition =>
            definition.Code.StartsWith("tasks.form_", StringComparison.Ordinal)
            && !definition.PlatformOnly
            && !definition.IsCustomerPortal
        );

        Assert.Equal(13, staffDefinitions.Count());
        Assert.Equal(13, staffDefinitions.Count(definition => !definition.IsReserved));
        Assert.Equal(0, staffDefinitions.Count(definition => definition.IsReserved));
        // El preparador revisa y envía a externos; revelar, enlaces públicos y avisos son del admin.
        var employee = PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee);
        Assert.Contains(TasksPermissions.FormRequestsRead, employee);
        Assert.Contains(TasksPermissions.FormRequestsReview, employee);
        Assert.Contains(TasksPermissions.FormRequestsSendExternal, employee);
        Assert.DoesNotContain(TasksPermissions.FormSubmissionsReveal, employee);
        Assert.DoesNotContain(TasksPermissions.FormIntakeLinksManage, employee);
        Assert.DoesNotContain(TasksPermissions.FormConsentsManage, employee);
        Assert.DoesNotContain(TasksPermissions.FormTemplatesConfigureActions, employee);
        Assert.All(
            staffDefinitions,
            definition => Assert.Equal(!definition.IsReserved, tenantAdmin.Contains(definition.Code))
        );
    }

    /// <summary>
    /// La capa de configuración de plataforma de Communication y los topes de subida de CloudStorage
    /// son PlatformOnly: sin caso de uso tenant-propio, ningún rol de tenant los recibe por defecto ni
    /// un rol custom puede incluirlos (mismo criterio que signature.constraints.manage).
    /// </summary>
    [Theory]
    [InlineData(PermissionCatalog.CommunicationPlatformManage)]
    [InlineData(PermissionCatalog.CommunicationConstraintsManage)]
    [InlineData(PermissionCatalog.CommunicationPlatformAnalyticsRead)]
    [InlineData(PermissionCatalog.CloudStorageUploadPolicyManage)]
    [InlineData(PermissionCatalog.CloudStorageModerationManage)]
    [InlineData(PermissionCatalog.CloudStorageModerationBlock)]
    public void Platform_configuration_permissions_are_platform_only_and_never_reach_a_tenant_role(string code)
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.Equal(new[] { UserActorType.PlatformAdmin }, definition.EffectiveAllowedActorTypes);
        Assert.DoesNotContain(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal));
    }

    /// <summary>Escribirle a un número que no es cliente se salta la cartera y la política de contacto: es
    /// administrativo. El admin lo recibe por su bundle, el empleado no, y se puede delegar.</summary>
    [Fact]
    public void Sms_send_any_number_reaches_the_admin_and_stays_out_of_the_employee_bundle()
    {
        const string code = PermissionCatalog.SmsSendAnyNumber;
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.Equal("sms.send_any_number", code);
        Assert.Equal("sms", definition.Module);
        Assert.Null(definition.GatedModule);
        Assert.False(definition.IsDangerous);
        Assert.True(definition.IsAssignableByTenant);
        Assert.Contains(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.Contains(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemCustomerPortal));
    }

    [Fact]
    public void Every_permission_has_a_unique_code_and_id()
    {
        var all = PermissionCatalog.All;

        Assert.Equal(all.Count, all.Select(d => d.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(all.Count, all.Select(d => d.Id).Distinct().Count());
    }

    /// <summary>La oficina decide sobre SU facturación: el permiso se puede delegar a un rol propio. Por eso no es
    /// peligroso (un permiso peligroso nunca es delegable); el freno al reabrir una factura pagada en línea es el
    /// aviso fijo de reembolso del CRM.</summary>
    [Fact]
    public void Invoicing_status_override_can_be_delegated_and_comes_with_the_admin_bundle()
    {
        const string code = PermissionCatalog.InvoicingStatusOverride;
        var definition = PermissionCatalog.All.Single(d => d.Code == code);

        Assert.False(definition.IsDangerous);
        Assert.True(definition.IsAssignableByTenant);
        Assert.Contains(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.Contains(code, PermissionCatalog.SystemTenantAdminRootPermissions());
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemEmployee));
    }

    [Fact]
    public void Support_agent_is_platform_only_and_never_reaches_a_tenant_role()
    {
        // Atender chats de soporte es trabajo de la plataforma: no entra al bundle del admin de oficina.
        var definition = PermissionCatalog.All.Single(d => d.Code == PermissionCatalog.CommunicationSupportAgent);

        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.DoesNotContain(
            PermissionCatalog.CommunicationSupportAgent,
            PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin)
        );
        Assert.DoesNotContain(
            PermissionCatalog.CommunicationSupportAgent,
            PermissionCatalog.DefaultsFor(UserActorType.TenantAdmin)
        );
    }

    [Theory]
    [InlineData("platform.config.read", "3fcb4b70-f79a-4ffc-a71b-9592244ececa")]
    [InlineData("platform.quota_policy.manage", "2a438f2a-3172-4442-bbce-14ab261db1d4")]
    [InlineData("platform.applications.access.manage", "e427f474-114d-4fce-bf3f-3f8cfe53b312")]
    [InlineData("platform.tenants.channels.manage", "23eb7164-3ac5-4727-95d2-5341edc5fe85")]
    [InlineData("platform.security.session_policy.manage", "09c9c31a-e2f9-4909-b4a3-cc3052800e04")]
    [InlineData("platform.terms.publish", "2cc9d354-d76f-4970-b440-6663d3e1ec74")]
    [InlineData("platform.wallet.pricing.publish", "4dfc3c3b-18c1-402b-a946-a04e9ff35ab3")]
    [InlineData("platform.demos.manage", "89fb1806-dc3f-4287-aa16-2b8dc835698d")]
    [InlineData("platform.demos.bookings.read", "a5ea88f7-f530-4958-8e82-2f9a9b04393e")]
    [InlineData("platform.demos.bookings.manage", "d755df98-8d89-40a3-9903-f4cb5455eb3a")]
    [InlineData("platform.operations.repair", "65304a98-4082-47b0-b802-c47fd7a878c1")]
    [InlineData("platform.onboarding.manage", "9476c36e-9cfc-48d0-b792-5b84ebd65788")]
    [InlineData("platform.onboarding.refund", "5d5428b3-82da-4138-9b1b-a5b4960e55ce")]
    [InlineData("platform.operators.read", "b8cb8842-070c-48d8-b0aa-eecb8cef8130")]
    [InlineData("platform.operators.manage", "f49456e1-4fc0-4b38-8408-f08bbb156634")]
    [InlineData("platform.operators.roles.assign", "6c903f6b-e38b-41e7-ae89-e9f2dd288687")]
    [InlineData("platform.operators.owner.assign", "5736b6c1-9f34-4fcd-a669-6d1608d5a175")]
    [InlineData("platform.roles.read", "1ecf2f65-7d21-432c-8e63-bdd32d8a1783")]
    [InlineData("platform.roles.manage", "602c16df-f600-4415-812e-df7b27ebd003")]
    [InlineData("platform.audit.read", "ad1215bd-52bf-43fb-afe2-9c02a1dade3b")]
    [InlineData("platform.audit.export", "2e3e153a-de8d-4e69-a5b0-1fcea82244d1")]
    [InlineData("platform.security.sessions.read", "e141d4ad-2c08-4f4b-82c8-298b35c73779")]
    [InlineData("platform.security.sessions.revoke", "6711600c-a705-4b9d-8512-60fca83e5d8f")]
    [InlineData("platform.security.events.read", "3b9cd8e7-d868-46e2-a992-9633dd28e219")]
    [InlineData("platform.security.mfa_policy.manage", "94e5e19e-8b2a-42bb-90fc-df45e1defb12")]
    [InlineData("platform.security.emergency.approve", "e860322f-fc62-416c-89bb-75e420af07e9")]
    [InlineData("platform.security.incident.contain", "fb8d1495-76e4-41bc-a925-64b248e4b43c")]
    [InlineData("platform.security.access_review.manage", "1db163b0-5071-49dd-b9da-d7930bacb22c")]
    [InlineData("platform.security.authorization_mode.manage", "8736dc08-1417-4d6f-9522-804a9ed13693")]
    [InlineData("platform.tenants.read", "f970f477-dcb2-4d29-b4d6-ac2bc13e8d12")]
    [InlineData("platform.tenants.profile.read", "ef168842-cb41-42bf-89a8-aa11ae587542")]
    [InlineData("platform.tenants.export", "87d85b45-52de-4db1-9004-72c1b5dced55")]
    [InlineData("platform.tenants.create", "53ff23e4-1a52-4cf3-950f-775031e0ba09")]
    [InlineData("platform.tenants.status.manage", "1d714b41-92bd-42cc-b841-9c35b4d6c2b7")]
    [InlineData("platform.tenants.close", "861be350-4153-4b10-bea3-0fd8717b24e3")]
    [InlineData("platform.tenants.retention.manage", "f295b572-361a-4ec3-b3ec-00d892c46915")]
    [InlineData("platform.tenants.exports.release", "5d0c2f6e-8f0b-4e52-9d1b-6a1f2c7be940")]
    [InlineData("platform.tenants.branding.manage", "3cf37a22-736e-49a1-b090-70dab4697936")]
    [InlineData("platform.tenants.users.read", "9fb44146-2d50-4ecb-9a60-766d40d43104")]
    [InlineData("platform.tenants.users.manage", "ebd96531-7cb6-4fa8-9eaa-1f7b341fe655")]
    [InlineData("platform.tenants.audit.read", "6dc1fa44-3206-4cae-a823-102f05d92f4c")]
    [InlineData("platform.tenants.usage.read", "97bd8e39-acd5-4021-9338-1f63bf31ca94")]
    [InlineData("platform.usage.global.read", "deb15ec6-16e5-4000-b321-36a0fb86d4f7")]
    [InlineData("platform.subscriptions.read", "5635c397-b442-4e91-922f-176ff00a8a19")]
    [InlineData("platform.subscriptions.manage", "9270fb0b-d886-497a-ba24-cb28a894cea9")]
    [InlineData("platform.subscriptions.overrides.manage", "e4a65cf2-bccf-4830-960e-bba97c743185")]
    [InlineData("platform.subscriptions.discounts.manage", "2fe6e690-e417-4d91-98cd-8ce323b63c30")]
    [InlineData("platform.subscriptions.extensions.manage", "178003a4-187d-4a98-8f8e-8e3a3cb74cf8")]
    [InlineData("platform.catalog.read", "7d804616-8833-4614-90b9-df4c49238180")]
    [InlineData("platform.catalog.manage", "c57f20cc-727e-490b-8a1d-e4294d4c9bb5")]
    [InlineData("platform.pricing.publish", "eca78836-88a7-424b-b07e-2334b2f07f87")]
    [InlineData("platform.promotions.activate", "85bcbf8f-884a-451e-b076-790788a876a4")]
    [InlineData("platform.metrics.commercial.read", "31505a5c-6e5e-47b5-89a2-229e7bd95926")]
    [InlineData("platform.billing.read", "c7675d3e-3ce6-497c-bf4a-72896e9031b9")]
    [InlineData("platform.billing.payments.manage", "d6eec1fb-5f3d-462d-ac58-c21765271e15")]
    [InlineData("platform.billing.refunds.manage", "ce1d93b1-8252-40e2-a707-dff63fed9a48")]
    [InlineData("platform.billing.revenue.read", "5a923c55-20a1-486b-927d-b94a5353dbc7")]
    [InlineData("platform.billing.payment_methods.manage", "5e1b9849-3929-4d8e-949c-af844b1a5516")]
    [InlineData("platform.payments_client.reprocess", "caae54a2-e28a-4715-8804-ee45d0d6e3b3")]
    [InlineData("platform.wallet.read", "8669cf59-04e1-45d1-836a-780508016766")]
    [InlineData("platform.wallet.adjust", "5aa7355a-4da7-4e2a-bd90-0bbc48243a0f")]
    [InlineData("platform.wallet.freeze", "d742d66c-42ab-4ec0-a58a-8cc3639f4635")]
    [InlineData("platform.settings.domain.manage", "0fbb475a-7f8c-47c6-8254-8fe3abf25fb4")]
    [InlineData("platform.templates.manage", "33083fb7-d9d6-47df-949a-7d93d07a6097")]
    [InlineData("platform.email.providers.manage", "ff8fe5ee-1b23-4091-a932-8e74b9ef3284")]
    [InlineData("platform.demos.host", "8ad8d519-5450-4b5b-9679-6591d32234ca")]
    [InlineData("platform.support.supervise", "40dc9505-f03a-481a-94ba-2f1be4ca8e17")]
    [InlineData("platform.content.metadata.read", "842c747d-f864-4452-baee-d44bc8849f60")]
    [InlineData("platform.system.health.read", "47a6a218-f327-4c7f-903a-ac6c61f927a9")]
    [InlineData("platform.security.attestations.read", "8eb68598-447c-4695-bce8-2fb2e36aabe0")]
    [InlineData("platform.security.attestations.manage", "a5f47c59-34ee-49bb-8d26-1e26b455e4a1")]
    [InlineData("platform.security.incidents.read", "f1e293cc-e369-4256-8f85-b641f2d080a7")]
    [InlineData("platform.security.incidents.manage", "83276500-50ad-46ea-8a94-456b713d4e0d")]
    public void Platform_v2_permissions_exist_with_fixed_ids(string code, string id)
    {
        // Los 72 de §0.5 del plan v2: GUID fijo, módulo platform, solo operadores y fuera de cualquier default.
        var definition = Assert.Single(PermissionCatalog.All, d => d.Code == code);

        Assert.Equal(new Guid(id), definition.Id);
        Assert.Equal("platform", definition.Module);
        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.False(definition.IsReserved);
        Assert.Equal(new[] { UserActorType.PlatformAdmin }, definition.EffectiveAllowedActorTypes);
        Assert.DoesNotContain(code, PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin));
        Assert.DoesNotContain(code, PermissionCatalog.DefaultsFor(UserActorType.PlatformAdmin));
    }

    [Fact]
    public void Grant_only_permissions_are_platform_only()
    {
        // Solo llegan con una concesión de emergencia activa: nunca por rol (V2-F3-L02).
        Assert.Equal(["platform.security.incident.contain"], PermissionCatalog.GrantOnlyCodes);
        foreach (var code in PermissionCatalog.GrantOnlyCodes)
            Assert.True(Assert.Single(PermissionCatalog.All, d => d.Code == code).PlatformOnly);
    }

    [Fact]
    public void Platform_owner_defaults_cover_every_grantable_platform_permission()
    {
        // DV2-04: el Owner tiene todo lo concedible en la oficina de plataforma, salvo la contención (solo por
        // concesión) y ser anfitrión de demos (rol aparte).
        var expected = PermissionCatalog
            .All.Where(d =>
                d.PlatformOnly
                && !d.IsReserved
                && !PermissionCatalog.ServiceOnlyCodes.Contains(d.Code)
                && !PermissionCatalog.GrantOnlyCodes.Contains(d.Code)
                && d.Code != PermissionCatalog.PlatformDemosHost
            )
            .Select(d => d.Code)
            .ToHashSet();

        var owner = PermissionCatalog.SystemRoleDefaults(Role.SystemPlatformOwner).ToHashSet();

        Assert.Equal(expected, owner);
        Assert.Contains(PermissionCatalog.PlatformConfigRead, owner);
        // La analítica de Communication ya tiene endpoint (P-OPS-02): el Owner la recibe.
        Assert.Contains(PermissionCatalog.CommunicationPlatformAnalyticsRead, owner);
        // La biblioteca de formularios ya se gestiona desde la consola (P-OPS-15): el Owner la recibe.
        Assert.Contains(PermissionCatalog.FormsLibraryManage, owner);
        Assert.DoesNotContain(PermissionCatalog.PlatformSecurityIncidentContain, owner);
        Assert.DoesNotContain(PermissionCatalog.PlatformDemosHost, owner);
        Assert.DoesNotContain(PermissionCatalog.ScribeRender, owner);
        Assert.All(owner, code => Assert.True(Assert.Single(PermissionCatalog.All, d => d.Code == code).PlatformOnly));
    }

    // V2-F1-L06: los permisos del operador llegan solo por sus roles de plataforma.
    [Fact]
    public void Platform_admin_has_no_fallback_permissions()
    {
        Assert.Empty(PermissionCatalog.DefaultsFor(UserActorType.PlatformAdmin));
        Assert.NotEmpty(PermissionCatalog.DefaultsFor(UserActorType.TenantAdmin));
    }

    // D-112 (SP-25): calendar.read también deja ver los eventos internos de toda la oficina.
    [Fact]
    public void Calendar_read_says_it_shows_the_office_calendar_with_internal_events()
    {
        var definition = PermissionCatalog.All.Single(d => d.Code == CalendarPermissions.Read);

        Assert.Equal(
            "View the office calendar, including internal events, and check availability",
            definition.Description
        );
    }
}
