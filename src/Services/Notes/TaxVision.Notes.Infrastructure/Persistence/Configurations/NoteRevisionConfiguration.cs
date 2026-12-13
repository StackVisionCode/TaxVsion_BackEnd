using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Notes.Domain.Notes;

namespace TaxVision.Notes.Infrastructure.Persistence.Configurations;

/// <summary>F2-06 (PB-03): versiones anteriores del texto de cada nota.</summary>
public sealed class NoteRevisionConfiguration : IEntityTypeConfiguration<NoteRevision>
{
    public void Configure(EntityTypeBuilder<NoteRevision> builder)
    {
        builder.ToTable("NoteRevisions");
        builder.HasKey(r => r.Id);
        // Id generado en dominio: INSERT y no UPDATE al agregarla a una nota trackeada.
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.NoteId).IsRequired();
        builder.Property(r => r.PreviousContentHtml).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(r => r.EditedByUserId).IsRequired();
        builder.Property(r => r.EditedAtUtc).IsRequired();

        builder.HasIndex(r => new { r.NoteId, r.EditedAtUtc }).HasDatabaseName("IX_NoteRevisions_NoteId_EditedAtUtc");
    }
}
