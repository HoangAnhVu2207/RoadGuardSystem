using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class FieldPointEvidenceConfiguration : IEntityTypeConfiguration<FieldRepairPointEvidence>
{
    public void Configure(EntityTypeBuilder<FieldRepairPointEvidence> builder)
    {
        builder.ToTable("FieldRepairPointEvidence", t =>
        {
            t.HasTrigger("TR_FieldRepairPointEvidence_Immutable");
            t.HasCheckConstraint("CK_FieldRepairPointEvidence_Purpose", "[Purpose] IN (1,2,3)");
            t.HasCheckConstraint("CK_FieldRepairPointEvidence_Facts", "ISJSON([CaptureFactsJson])=1");
        });
        builder.HasKey(x => new { x.EntryId, x.FileId });
        builder.HasIndex(x => new { x.EntryId, x.CaptureOriginId }).IsUnique();
        builder.HasIndex(x => new { x.PointId, x.FileId });
        builder.Property(x => x.ChecksumSha256).IsRequired().IsUnicode(false).HasMaxLength(64);
        builder.Property(x => x.FileVersion).IsRequired().IsUnicode(false).HasMaxLength(200);
        builder.Property(x => x.MediaType).IsRequired().IsUnicode(false).HasMaxLength(120);
        builder.Property(x => x.CaptureFactsJson).IsRequired().HasMaxLength(8192);
        builder.HasOne<FieldRepairPointEntry>().WithMany().HasForeignKey(x => new { x.EntryId, x.PointId, x.ProjectId })
            .HasPrincipalKey(x => new { x.Id, x.PointId, x.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StoredFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class FieldPointReceiptConfiguration : IEntityTypeConfiguration<FieldRepairPointReceipt>
{
    public void Configure(EntityTypeBuilder<FieldRepairPointReceipt> builder)
    {
        builder.ToTable("FieldRepairPointReceipts", t =>
        {
            t.HasTrigger("TR_FieldRepairPointReceipts_Immutable");
            t.HasCheckConstraint("CK_FieldRepairPointReceipts_Outcome", "ISJSON([OutcomeJson])=1");
        });
        builder.HasKey(x => x.EntryId); builder.Property(x => x.EntryId).ValueGeneratedNever();
        builder.Property(x => x.OutcomeJson).IsRequired().HasMaxLength(262144);
        builder.HasOne<FieldRepairPointEntry>().WithOne().HasForeignKey<FieldRepairPointReceipt>(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
    }
}
