using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class FieldDiscoveryConfiguration : IEntityTypeConfiguration<FieldDiscovery>
{
    public void Configure(EntityTypeBuilder<FieldDiscovery> builder)
    {
        builder.ToTable("FieldDiscoveries", table => table.HasCheckConstraint("CK_FieldDiscoveries_State",
            "[State] IN ('DRAFT','PENDING_PM','SUPPLEMENT_REQUIRED','FAST_TRACK_READY','KEEP_NEW','LINK_EXISTING','REJECT')"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.State).IsUnicode(false).HasMaxLength(32);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.ProjectId, x.CrewId, x.ClientObservationId }).IsUnique();
        builder.HasIndex(x => new { x.ProjectId, x.State, x.Id });
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionTask>().WithMany().HasForeignKey(x => x.ParentTaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionAssignment>().WithMany().HasForeignKey(x => x.ParentAssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CrewId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldDiscoveryGrant>().WithMany().HasForeignKey(x => x.GrantId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairItem>().WithMany().HasForeignKey(x => x.RepairItemId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FieldDiscoveryGrantConfiguration : IEntityTypeConfiguration<FieldDiscoveryGrant>
{
    public void Configure(EntityTypeBuilder<FieldDiscoveryGrant> builder)
    {
        builder.ToTable("FieldDiscoveryGrants", table =>
        {
            table.HasCheckConstraint("CK_FieldDiscoveryGrants_Time", "[EndsAt] > [StartsAt]");
            table.HasCheckConstraint("CK_FieldDiscoveryGrants_Scope", "ISJSON([ScopeJson]) = 1");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.Property(x => x.DefectTypeCode).HasMaxLength(80).IsUnicode(false);
        builder.Property(x => x.RepairPlan).HasMaxLength(1000);
        builder.Property(x => x.RevocationReason).HasMaxLength(1000);
        builder.HasIndex(x => new { x.ProjectId, x.ParentTaskId, x.ParentAssignmentId });
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionTask>().WithMany().HasForeignKey(x => x.ParentTaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionAssignment>().WithMany().HasForeignKey(x => x.ParentAssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CrewId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.GrantedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairPolicyRevision>().WithMany().HasForeignKey(x => x.PolicyRevisionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RoadSegment>().WithMany().HasForeignKey(x => x.SegmentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FieldDiscoveryEntryConfiguration : IEntityTypeConfiguration<FieldDiscoveryEntry>
{
    public void Configure(EntityTypeBuilder<FieldDiscoveryEntry> builder)
    {
        builder.ToTable("FieldDiscoveryEntries", table => table.HasCheckConstraint("CK_FieldDiscoveryEntries_Json",
            "ISJSON([PayloadJson]) = 1 AND ISJSON([ReasonsJson]) = 1 AND ([OutcomeJson] IS NULL OR ISJSON([OutcomeJson]) = 1)"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ContentHash).IsUnicode(false).HasMaxLength(64);
        builder.Property(x => x.Kind).IsUnicode(false).HasMaxLength(32);
        builder.HasIndex(x => new { x.ProjectId, x.OriginId }).IsUnique();
        builder.HasIndex(x => new { x.ObservationId, x.RecordedAt });
        builder.HasOne<FieldDiscovery>().WithMany().HasForeignKey(x => x.ObservationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FieldDiscoveryEvidenceConfiguration : IEntityTypeConfiguration<FieldDiscoveryEvidence>
{
    public void Configure(EntityTypeBuilder<FieldDiscoveryEvidence> builder)
    {
        builder.ToTable("FieldDiscoveryEvidence");
        builder.HasKey(x => new { x.EntryId, x.FileId });
        builder.Property(x => x.Checksum).IsUnicode(false).HasMaxLength(64);
        builder.Property(x => x.Version).IsUnicode(false).HasMaxLength(200);
        builder.HasOne<FieldDiscoveryEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StoredFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
    }
}
