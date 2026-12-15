namespace BuildingBlocks.Authorization;

/// <summary>
/// Permisos de plataforma (solo operadores). Mismo patrón que <see cref="ScribePermissions"/>: claves
/// punteadas en minúsculas usadas como claim "perm" en el JWT y como policy en los endpoints.
/// </summary>
public static class PlatformPermissions
{
    public const string ConfigRead = "platform.config.read";
    public const string QuotaPolicyManage = "platform.quota_policy.manage";
    public const string ApplicationsAccessManage = "platform.applications.access.manage";
    public const string TenantsChannelsManage = "platform.tenants.channels.manage";
    public const string SecuritySessionPolicyManage = "platform.security.session_policy.manage";
    public const string TermsPublish = "platform.terms.publish";
    public const string WalletPricingPublish = "platform.wallet.pricing.publish";
    public const string DemosManage = "platform.demos.manage";
    public const string DemosBookingsRead = "platform.demos.bookings.read";
    public const string DemosBookingsManage = "platform.demos.bookings.manage";
    public const string OperationsRepair = "platform.operations.repair";
    public const string OnboardingManage = "platform.onboarding.manage";
    public const string OnboardingRefund = "platform.onboarding.refund";

    // Plan v2 (§0.5, filas 14–72): los endpoints llegan en sus lotes.
    public const string OperatorsRead = "platform.operators.read";
    public const string OperatorsManage = "platform.operators.manage";
    public const string OperatorsRolesAssign = "platform.operators.roles.assign";
    public const string OperatorsOwnerAssign = "platform.operators.owner.assign";
    public const string RolesRead = "platform.roles.read";
    public const string RolesManage = "platform.roles.manage";
    public const string AuditRead = "platform.audit.read";
    public const string AuditExport = "platform.audit.export";
    public const string SecuritySessionsRead = "platform.security.sessions.read";
    public const string SecuritySessionsRevoke = "platform.security.sessions.revoke";
    public const string SecurityEventsRead = "platform.security.events.read";
    public const string SecurityMfaPolicyManage = "platform.security.mfa_policy.manage";
    public const string SecurityEmergencyApprove = "platform.security.emergency.approve";
    public const string SecurityIncidentContain = "platform.security.incident.contain";
    public const string SecurityAccessReviewManage = "platform.security.access_review.manage";
    public const string SecurityAuthorizationModeManage = "platform.security.authorization_mode.manage";
    public const string TenantsRead = "platform.tenants.read";
    public const string TenantsProfileRead = "platform.tenants.profile.read";
    public const string TenantsExport = "platform.tenants.export";
    public const string TenantsCreate = "platform.tenants.create";
    public const string TenantsStatusManage = "platform.tenants.status.manage";
    public const string TenantsClose = "platform.tenants.close";
    public const string TenantsRetentionManage = "platform.tenants.retention.manage";
    public const string TenantsExportsRelease = "platform.tenants.exports.release";
    public const string TenantsBrandingManage = "platform.tenants.branding.manage";
    public const string TenantsUsersRead = "platform.tenants.users.read";
    public const string TenantsUsersManage = "platform.tenants.users.manage";
    public const string TenantsAuditRead = "platform.tenants.audit.read";
    public const string TenantsUsageRead = "platform.tenants.usage.read";
    public const string UsageGlobalRead = "platform.usage.global.read";
    public const string SubscriptionsRead = "platform.subscriptions.read";
    public const string SubscriptionsManage = "platform.subscriptions.manage";
    public const string SubscriptionsOverridesManage = "platform.subscriptions.overrides.manage";
    public const string SubscriptionsDiscountsManage = "platform.subscriptions.discounts.manage";
    public const string SubscriptionsExtensionsManage = "platform.subscriptions.extensions.manage";
    public const string CatalogRead = "platform.catalog.read";
    public const string CatalogManage = "platform.catalog.manage";
    public const string PricingPublish = "platform.pricing.publish";
    public const string PromotionsActivate = "platform.promotions.activate";
    public const string MetricsCommercialRead = "platform.metrics.commercial.read";
    public const string BillingRead = "platform.billing.read";
    public const string BillingPaymentsManage = "platform.billing.payments.manage";
    public const string BillingRefundsManage = "platform.billing.refunds.manage";
    public const string BillingRevenueRead = "platform.billing.revenue.read";
    public const string BillingPaymentMethodsManage = "platform.billing.payment_methods.manage";
    public const string PaymentsClientReprocess = "platform.payments_client.reprocess";
    public const string WalletRead = "platform.wallet.read";
    public const string WalletAdjust = "platform.wallet.adjust";
    public const string WalletFreeze = "platform.wallet.freeze";
    public const string SettingsDomainManage = "platform.settings.domain.manage";
    public const string TemplatesManage = "platform.templates.manage";
    public const string EmailProvidersManage = "platform.email.providers.manage";
    public const string DemosHost = "platform.demos.host";
    public const string SupportSupervise = "platform.support.supervise";
    public const string ContentMetadataRead = "platform.content.metadata.read";
    public const string SystemHealthRead = "platform.system.health.read";
    public const string SecurityAttestationsRead = "platform.security.attestations.read";
    public const string SecurityAttestationsManage = "platform.security.attestations.manage";
    public const string SecurityIncidentsRead = "platform.security.incidents.read";
    public const string SecurityIncidentsManage = "platform.security.incidents.manage";

    // F9: avisos DMCA de plataforma (CloudStorage).
    public const string LegalDmcaRead = "platform.legal.dmca.read";
    public const string LegalDmcaManage = "platform.legal.dmca.manage";

    // Legal Center de la consola: leer términos, borradores, historial y aceptación (D-09).
    public const string LegalRead = "platform.legal.read";

    // F9 huecos: precios de modelos de IA y tarifas de SMS (costes internos de la plataforma).
    public const string CostRatesManage = "platform.cost_rates.manage";

    // Credenciales de los proveedores de pago y SMS de la plataforma, guardadas cifradas en la BD.
    public const string BillingProvidersManage = "platform.billing.providers.manage";
    public const string SmsProvidersManage = "platform.sms.providers.manage";

    // Apps de Google, Microsoft y Dropbox con las que las oficinas conectan su correo y sus drives.
    public const string ConnectorsProvidersManage = "platform.connectors.providers.manage";
    public const string StorageProvidersManage = "platform.storage.providers.manage";

    // Tasas por milla del IRS y plazo mínimo del recorrido GPS (Mobile).
    public const string MileageRatesManage = "platform.mileage_rates.manage";

    // D-38: Finanzas aprueba descuentos de códigos sobre el tope, cambios de regla en códigos activos y el tope.
    public const string PromotionsDiscountsApprove = "platform.promotions.discounts.approve";
}
