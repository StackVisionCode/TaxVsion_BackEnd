namespace BuildingBlocks.RateLimiting;

public static partial class RateLimitPolicyCatalog
{
    public static readonly RateLimitPolicyDefinition BillingInvoiceRead = Define(
        "billing.f.invoice_read",
        RateLimitCategory.F,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 300,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 3000
    );

    public static readonly RateLimitPolicyDefinition BillingIssuerProfileRead = Define(
        "billing.f.issuer_profile_read",
        RateLimitCategory.F,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 300,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 3000
    );

    public static readonly RateLimitPolicyDefinition BillingInvoiceManage = Define(
        "billing.g.invoice_manage",
        RateLimitCategory.G,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 60,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 600
    );

    public static readonly RateLimitPolicyDefinition BillingInvoiceIssue = Define(
        "billing.g.invoice_issue",
        RateLimitCategory.G,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 60,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 600
    );

    public static readonly RateLimitPolicyDefinition BillingIssuerProfileManage = Define(
        "billing.g.issuer_profile_manage",
        RateLimitCategory.G,
        RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User,
        [RateLimitPartitionDimension.Tenant],
        quota: 60,
        windowSeconds: 60,
        RateLimitAlgorithm.TokenBucket,
        overlayQuota: 600
    );

    // CP-08 (D-45): BillingExportsController.Invoices — CSV de todas las facturas de la oficina. Por usuario y con cupo corto,
    // como signature.i.document_export: es la salida de la oficina, no una descarga diaria.
    public static readonly RateLimitPolicyDefinition BillingOfficeExport = Define(
        "billing.i.office_export",
        RateLimitCategory.I,
        RateLimitPartitionDimension.User,
        [],
        quota: 5,
        windowSeconds: 600,
        RateLimitAlgorithm.FixedWindow
    );
}
