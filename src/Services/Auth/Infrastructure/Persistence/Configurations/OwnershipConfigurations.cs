using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Ownership;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Transferencias de dueño de cada oficina (D-32). Una sola pendiente por oficina.</summary>
public sealed class OwnershipTransferConfiguration : IEntityTypeConfiguration<OwnershipTransfer>
{
    public void Configure(EntityTypeBuilder<OwnershipTransfer> builder)
    {
        builder.ToTable("OwnershipTransfers");
        builder.HasKey(transfer => transfer.Id);
        builder.Ignore(transfer => transfer.DomainEvents);
        builder.Property(transfer => transfer.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        // Aceptar y cancelar a la vez: el segundo choca (409).
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        builder
            .HasIndex(transfer => transfer.TenantId)
            .IsUnique()
            .HasFilter("[Status] = 'Pending'")
            .HasDatabaseName("UX_OwnershipTransfers_Pending");
        builder.HasIndex(transfer => new { transfer.TenantId, transfer.CreatedAtUtc });
        builder.HasIndex(transfer => new { transfer.Status, transfer.ExpiresAtUtc });
    }
}

/// <summary>Pedidos de soporte de identidad (D-31, D-32 paso 3). Tabla de la oficina de plataforma.</summary>
public sealed class IdentitySupportRequestConfiguration : IEntityTypeConfiguration<IdentitySupportRequest>
{
    public void Configure(EntityTypeBuilder<IdentitySupportRequest> builder)
    {
        builder.ToTable("IdentitySupportRequests");
        builder.HasKey(request => request.Id);
        builder.Ignore(request => request.DomainEvents);
        builder.Ignore(request => request.IsPending);
        builder.Property(request => request.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder
            .Property(request => request.TicketNumber)
            .HasMaxLength(IdentitySupportRequest.MaxTicketLength)
            .IsRequired();
        builder.Property(request => request.Reason).HasMaxLength(500).IsRequired();
        builder.Property(request => request.CloseReason).HasMaxLength(500);
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        // Un pedido pendiente por tipo y cuenta, también con dos operadores a la vez.
        builder
            .HasIndex(request => new { request.Kind, request.TargetUserId })
            .IsUnique()
            .HasFilter("[Status] = 'Pending'")
            .HasDatabaseName("UX_IdentitySupportRequests_Pending");
        builder.HasIndex(request => new { request.TargetTenantId, request.Status });
        builder.HasIndex(request => request.RequestedAtUtc);
    }
}

/// <summary>Una sola fila (<c>Id = "global"</c>) con los plazos del soporte de identidad.</summary>
public sealed class IdentitySupportPolicyConfiguration : IEntityTypeConfiguration<IdentitySupportPolicy>
{
    public void Configure(EntityTypeBuilder<IdentitySupportPolicy> builder)
    {
        builder.ToTable("IdentitySupportPolicies");
        builder.HasKey(policy => policy.Id);
        builder.Property(policy => policy.Id).HasMaxLength(16).ValueGeneratedNever();
        builder.Ignore(policy => policy.MfaResetWait);
        builder.Ignore(policy => policy.OwnerChangeWait);
        builder.Ignore(policy => policy.TransferAcceptWindow);
        builder.Ignore(policy => policy.TransferRevertWindow);
        builder.Property(policy => policy.Version).IsRowVersion();
    }
}
