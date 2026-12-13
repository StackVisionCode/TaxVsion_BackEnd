using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class OperatorPlanChangeProposalConfiguration : IEntityTypeConfiguration<OperatorPlanChangeProposal>
{
    public void Configure(EntityTypeBuilder<OperatorPlanChangeProposal> builder)
    {
        builder.ToTable("OperatorPlanChangeProposals");
        builder.HasKey(proposal => proposal.Id);
        builder.Property(proposal => proposal.Id).ValueGeneratedNever();

        builder.Property(proposal => proposal.TenantId).IsRequired();
        builder.Property(proposal => proposal.PlanCode).HasMaxLength(100).IsRequired();
        builder.Property(proposal => proposal.PlanName).HasMaxLength(200).IsRequired();
        builder.Property(proposal => proposal.BillingCycle).HasMaxLength(20).IsRequired();
        builder.Property(proposal => proposal.Direction).HasMaxLength(20).IsRequired();
        builder.Property(proposal => proposal.AmountCents).IsRequired();
        builder.Property(proposal => proposal.Currency).HasMaxLength(3).IsRequired();
        builder.Property(proposal => proposal.ChargedNow).IsRequired();
        builder.Property(proposal => proposal.EffectiveAtUtc);
        builder
            .Property(proposal => proposal.Reason)
            .HasMaxLength(OperatorPlanChangeProposal.MaxReasonLength)
            .IsRequired();
        builder.Property(proposal => proposal.ProposedByUserId).IsRequired();
        builder.Property(proposal => proposal.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(proposal => proposal.CreatedAtUtc).IsRequired();
        builder.Property(proposal => proposal.ExpiresAtUtc).IsRequired();
        builder.Property(proposal => proposal.DecidedAtUtc);
        builder.Property(proposal => proposal.DecidedByUserId);
        builder.Property(proposal => proposal.RowVersion).IsRowVersion();

        builder.HasIndex(proposal => new { proposal.TenantId, proposal.Status });
    }
}
