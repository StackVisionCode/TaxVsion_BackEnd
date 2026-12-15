using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.OfficeExports;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Pedidos de exportación de las oficinas bloqueadas o cerradas. Tabla de la oficina de plataforma.</summary>
public sealed class OfficeExportRequestConfiguration : IEntityTypeConfiguration<OfficeExportRequest>
{
    public void Configure(EntityTypeBuilder<OfficeExportRequest> builder)
    {
        builder.ToTable("OfficeExportRequests");
        builder.HasKey(request => request.Id);
        builder.Ignore(request => request.DomainEvents);
        builder.Ignore(request => request.IsPending);
        builder.Ignore(request => request.TicketNumber);
        builder.Property(request => request.Sequence).UseIdentityColumn();
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(request => request.OfficeState).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(request => request.Purpose).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(request => request.DeclineReason).HasConversion<string>().HasMaxLength(32);
        builder.Property(request => request.Note).HasMaxLength(OfficeExportRequest.MaxNoteLength);
        builder.Property(request => request.OperatorNote).HasMaxLength(OfficeExportRequest.MaxNoteLength);
        // Dos operadores a la vez: el segundo choca (409).
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        builder
            .HasIndex(request => request.OfficeTenantId)
            .IsUnique()
            .HasFilter("[Status] = 'Pending'")
            .HasDatabaseName("UX_OfficeExportRequests_Pending");
        builder.HasIndex(request => new { request.OfficeTenantId, request.RequestedAtUtc });
        builder.HasIndex(request => new { request.Status, request.LastAlertAtUtc });
    }
}

/// <summary>Una sola fila (<c>Id = "global"</c>) con los plazos del pedido de exportación.</summary>
public sealed class OfficeExportPolicyConfiguration : IEntityTypeConfiguration<OfficeExportPolicy>
{
    public void Configure(EntityTypeBuilder<OfficeExportPolicy> builder)
    {
        builder.ToTable("OfficeExportPolicies");
        builder.HasKey(policy => policy.Id);
        builder.Property(policy => policy.Id).HasMaxLength(16).ValueGeneratedNever();
        builder.Property(policy => policy.Version).IsRowVersion();
    }
}
