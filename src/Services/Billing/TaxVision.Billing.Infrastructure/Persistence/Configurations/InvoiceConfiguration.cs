using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Billing.Domain.Invoices;

namespace TaxVision.Billing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF de la factura. Snapshots/descuento/líneas como columnas JSON (owned types con ToJson);
/// cada Money va como "cents|CUR" vía MoneyToStringConverter (escalar, sin owned-type). RowVersion =
/// concurrencia optimista.
/// </summary>
public sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> b)
    {
        b.ToTable("Invoices");
        b.HasKey(i => i.Id);

        b.Property(i => i.TenantId).IsRequired();
        b.Property(i => i.InvoiceNumber).HasMaxLength(64);
        b.Property(i => i.IssueTimeZoneId).HasMaxLength(64);
        b.Property(i => i.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(i => i.Currency).HasMaxLength(3).IsRequired();
        b.Property(i => i.PoNumber).HasMaxLength(128);
        b.Property(i => i.Summary).HasMaxLength(512);
        b.Property(i => i.Notes).HasMaxLength(4000);
        b.Property(i => i.PaymentMethod).HasConversion<string>().HasMaxLength(32);
        // Condiciones de cobro congeladas al crear el borrador (null = factura de antes de la F1).
        b.Property(i => i.PaymentTerms).HasConversion<string>().HasMaxLength(32);
        b.Property(i => i.PaymentInstructions).HasMaxLength(Domain.Settings.TenantBillingSettings.TextMaxLength);
        b.Property(i => i.InvoiceFooter).HasMaxLength(Domain.Settings.TenantBillingSettings.TextMaxLength);
        b.Property(i => i.ReceiptNumber).HasMaxLength(96);
        b.Property(i => i.ReceiptHash).HasMaxLength(64);
        b.Property(i => i.PdfKey).HasMaxLength(200);
        // Anulación (void): fecha + motivo. Nullable — solo se rellenan al anular.
        b.Property(i => i.VoidedAtUtc);
        b.Property(i => i.VoidReason).HasMaxLength(512);

        // Reemisión enlazada (item 6.3): enlaces débiles (sin FK) + crédito arrastrado.
        b.Property(i => i.ReplacesInvoiceId);
        b.Property(i => i.ReplacedByInvoiceId);
        b.Property(i => i.CarriedCreditCents).HasDefaultValue(0L);
        b.Property(i => i.RowVersion).IsRowVersion();

        // CustomerId denormalizado desde el snapshot (que va como JSON opaco): habilita filtrar/indexar
        // facturas por cliente para la visibilidad por-asignación (P2).
        b.Property(i => i.CustomerId).IsRequired();

        // Centavos sumables en SQL (el Money va como texto): columnas calculadas persistidas, sombra de solo lectura.
        b.Property<long>(InvoiceCentsColumns.Total).HasComputedColumnSql(InvoiceCentsColumns.CentsOf("Total"), true);
        b.Property<long>(InvoiceCentsColumns.AmountPaid)
            .HasComputedColumnSql(InvoiceCentsColumns.CentsOf("AmountPaid"), true);
        b.Property<long>(InvoiceCentsColumns.AmountDue)
            .HasComputedColumnSql(InvoiceCentsColumns.CentsOf("AmountDue"), true);

        b.HasIndex(i => new { i.TenantId, i.InvoiceNumber }).IsUnique().HasFilter("[InvoiceNumber] IS NOT NULL");
        // Aging del dashboard: pendientes por estado sin lookups. AmountDue va porque SQL Server expande la calculada.
        b.HasIndex(i => new { i.TenantId, i.Status })
            .IncludeProperties(
                InvoiceCentsColumns.AmountDue,
                nameof(Invoice.AmountDue),
                nameof(Invoice.DueDateUtc),
                nameof(Invoice.IssueDateUtc),
                nameof(Invoice.Currency),
                nameof(Invoice.CustomerId),
                nameof(Invoice.InvoiceNumber),
                nameof(Invoice.DeletedAtUtc)
            );
        b.HasIndex(i => new { i.TenantId, i.CustomerId });
        // Facturado por mes del dashboard.
        b.HasIndex(i => new { i.TenantId, i.IssueDateUtc })
            .IncludeProperties(
                nameof(Invoice.Status),
                InvoiceCentsColumns.Total,
                nameof(Invoice.Currency),
                nameof(Invoice.CustomerId),
                nameof(Invoice.DeletedAtUtc)
            );
        // Orden del listado y moneda de la factura más reciente.
        b.HasIndex(i => new { i.TenantId, i.CreatedAtUtc })
            .IncludeProperties(
                nameof(Invoice.Status),
                nameof(Invoice.Currency),
                nameof(Invoice.CustomerId),
                nameof(Invoice.DeletedAtUtc)
            );

        // Totales Money como escalar "cents|CUR".
        var money = new MoneyToStringConverter();
        b.Property(i => i.Subtotal).HasConversion(money).HasMaxLength(32).IsRequired();
        b.Property(i => i.TaxTotal).HasConversion(money).HasMaxLength(32).IsRequired();
        b.Property(i => i.DiscountTotal).HasConversion(money).HasMaxLength(32).IsRequired();
        b.Property(i => i.Total).HasConversion(money).HasMaxLength(32).IsRequired();
        b.Property(i => i.AmountPaid).HasConversion(money).HasMaxLength(32).IsRequired();
        b.Property(i => i.AmountDue).HasConversion(money).HasMaxLength(32).IsRequired();

        // Marcas de sincronización (BIL-3b): las lee el job de reconciliación.
        b.Property(i => i.PaymentLinkSyncedDue).HasConversion(money).HasMaxLength(32);
        b.Property(i => i.StockSyncedAtUtc);

        // Snapshots (records) como JSON string — STJ los materializa por su ctor posicional.
        b.Property(i => i.Customer)
            .HasConversion(new JsonValueConverter<Domain.ValueObjects.CustomerSnapshot>())
            .HasColumnType("nvarchar(max)")
            .IsRequired();
        b.Property(i => i.Issuer)
            .HasConversion(new JsonValueConverter<Domain.ValueObjects.IssuerSnapshot>())
            .HasColumnType("nvarchar(max)");

        // Descuento a nivel factura: Fase posterior (no se usa en Fase 1).
        b.Ignore(i => i.Discount);
        b.Ignore(i => i.CurrentPdfFileId);
        b.Ignore(i => i.DomainEvents);

        // Líneas en tabla propia; cada Money como "cents|CUR".
        b.OwnsMany(
            i => i.Lines,
            lb =>
            {
                lb.ToTable("InvoiceLineItems");
                lb.WithOwner().HasForeignKey(l => l.InvoiceId);
                lb.HasKey(l => l.Id);
                lb.Property(l => l.Description).HasMaxLength(1000).IsRequired();
                lb.Property(l => l.UnitAmount).HasConversion(new MoneyToStringConverter()).HasMaxLength(32);
                lb.Property(l => l.TaxAmount).HasConversion(new MoneyToStringConverter()).HasMaxLength(32);
                lb.Property(l => l.LineTotal).HasConversion(new MoneyToStringConverter()).HasMaxLength(32);
                // Referencia débil al ítem del catálogo (sin FK cross-service). Nullable.
                lb.Property(l => l.CatalogItemId);
            }
        );

        // Enlaces de pago (Fase 2A): entidad NORMAL (no owned) en tabla propia — la Fase 3 la busca por
        // ExternalPayableId, transiciona estados e indexa. La colección se llena por campo (_paymentLinks).
        b.HasMany(i => i.PaymentLinks).WithOne().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Cascade);
        b.Metadata.FindNavigation(nameof(Invoice.PaymentLinks))!.SetPropertyAccessMode(PropertyAccessMode.Field);

        // Rastro de auditoría de estado (item 6.2): entidad NORMAL append-only en tabla propia. Se llena por
        // campo (_statusChanges) desde los métodos de transición del agregado.
        b.HasMany(i => i.StatusChanges).WithOne().HasForeignKey(s => s.InvoiceId).OnDelete(DeleteBehavior.Cascade);
        b.Metadata.FindNavigation(nameof(Invoice.StatusChanges))!.SetPropertyAccessMode(PropertyAccessMode.Field);

        // Pagos aplicados (BIL-1): entidad hija append-only, se llena por campo (_payments).
        b.HasMany(i => i.Payments).WithOne().HasForeignKey(p => p.InvoiceId).OnDelete(DeleteBehavior.Cascade);
        b.Metadata.FindNavigation(nameof(Invoice.Payments))!.SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>Mapeo de los pagos aplicados a la factura. (InvoiceId, Source, SourceReference) único: un
/// mismo pago no se aplica dos veces.</summary>
public sealed class InvoicePaymentConfiguration : IEntityTypeConfiguration<InvoicePayment>
{
    public void Configure(EntityTypeBuilder<InvoicePayment> b)
    {
        b.ToTable("InvoicePayments");
        b.HasKey(p => p.Id);
        // Id asignado por el dominio: sin esto EF marca la fila nueva como Modified (ver InvoiceStatusChange).
        b.Property(p => p.Id).ValueGeneratedNever();
        b.Property(p => p.InvoiceId).IsRequired();
        // Oficina copiada de la factura: "cobrado por mes" filtra pagos sin recorrer las facturas.
        b.Property(p => p.TenantId).IsRequired();
        b.Property(p => p.Source).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(p => p.SourceReference).HasMaxLength(InvoicePayment.ReferenceMaxLength).IsRequired();
        b.Property(p => p.Amount).HasConversion(new MoneyToStringConverter()).HasMaxLength(32).IsRequired();
        b.Property<long>(InvoiceCentsColumns.Payment).HasComputedColumnSql(InvoiceCentsColumns.CentsOf("Amount"), true);
        b.Property(p => p.Method).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(p => p.PaidAtUtc).IsRequired();
        b.Property(p => p.RecordedByUserId);
        b.Property(p => p.ExceedsDueCents).IsRequired();
        // Corrección de estado: un pago revertido no se borra, queda en el historial con quién y por qué.
        b.Property(p => p.ReversedAtUtc);
        b.Property(p => p.ReversedByUserId);
        b.Property(p => p.ReversalReason).HasMaxLength(500);
        b.Ignore(p => p.IsActive);
        b.Ignore(p => p.NeedsProviderRefund);
        b.Ignore(p => p.ReversedAtProvider);
        b.Ignore(p => p.IsCarriedCredit);
        b.HasIndex(p => new
            {
                p.InvoiceId,
                p.Source,
                p.SourceReference,
            })
            .IsUnique();
        // Cobrado por mes del dashboard: solo pagos vigentes. ReversedAtUtc va incluida porque, con un filtro IS NULL,
        // SQL Server vuelve a evaluarlo y sin la columna haría un lookup por fila.
        b.HasIndex(p => new { p.TenantId, p.PaidAtUtc })
            .HasFilter("[ReversedAtUtc] IS NULL")
            .IncludeProperties(
                InvoiceCentsColumns.Payment,
                nameof(InvoicePayment.Source),
                nameof(InvoicePayment.InvoiceId),
                nameof(InvoicePayment.ReversedAtUtc)
            );
    }
}

/// <summary>Columnas calculadas con los centavos de cada Money ("cents|CUR"). Las lee el dashboard en SQL.</summary>
internal static class InvoiceCentsColumns
{
    public const string Total = "TotalCents";
    public const string AmountPaid = "AmountPaidCents";
    public const string AmountDue = "AmountDueCents";
    public const string Payment = "AmountCents";

    public static string CentsOf(string column) => $"CAST(LEFT([{column}], CHARINDEX('|', [{column}]) - 1) AS bigint)";
}

/// <summary>Mapeo del rastro de auditoría de estado (item 6.2). Tabla propia, append-only.</summary>
public sealed class InvoiceStatusChangeConfiguration : IEntityTypeConfiguration<InvoiceStatusChange>
{
    public void Configure(EntityTypeBuilder<InvoiceStatusChange> b)
    {
        b.ToTable("InvoiceStatusChanges");
        b.HasKey(s => s.Id);
        // Id lo asigna el dominio (BaseEntity, client-side). Sin ValueGeneratedNever, EF trata un Guid PK
        // como ValueGeneratedOnAdd → al anexar una fila nueva a una factura YA rastreada (Issue/ApplyPayment/
        // Void/ChangeStatus/Reissue) la marca Modified en vez de Added → emite UPDATE (0 filas) → conflicto
        // de concurrencia falso.
        b.Property(s => s.Id).ValueGeneratedNever();
        b.Property(s => s.InvoiceId).IsRequired();
        b.Property(s => s.FromStatus).HasConversion<string>().HasMaxLength(32);
        b.Property(s => s.ToStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(s => s.Trigger).HasMaxLength(32).IsRequired();
        b.Property(s => s.Reason).HasMaxLength(512);
        b.Property(s => s.ChangedByUserId);
        b.Property(s => s.ChangedAtUtc).IsRequired();
        b.HasIndex(s => new { s.InvoiceId, s.ChangedAtUtc });
    }
}
