using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class RepairLateClaimConfiguration : IEntityTypeConfiguration<RepairLateClaim>
{
    public void Configure(EntityTypeBuilder<RepairLateClaim> builder)
    {
        builder.ToTable("RepairLateClaims", table =>
        {
            table.HasCheckConstraint("CK_RepairLateClaims_State", "[State] IN ('DRAFT','PENDING_PM','SUPPLEMENT_REQUIRED','ACCEPTED_RESULT_ONLY','REJECTED') AND [Revision]>=0");
            table.HasTrigger("TR_RepairLateClaims_Scope");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.State).IsUnicode(false).HasMaxLength(32);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.BindingId, x.StartOriginId }).IsUnique();
        builder.HasIndex(x => new { x.ProjectId, x.TaskId, x.State, x.Id });
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairPackage>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairFieldTaskBinding>().WithMany().HasForeignKey(x => x.BindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionTask>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionAssignment>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CrewId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OfflineOperationBinding>().WithMany().HasForeignKey(x => x.SourceBindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OfflineSyncBatch>().WithMany().HasForeignKey(x => x.SourceBatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OfflineOperationAdmission>().WithMany().HasForeignKey(x => x.SourceAdmissionId).OnDelete(DeleteBehavior.Restrict);
        // Cross-scope origin identity is verified by the SQL scope trigger, not a global origin FK.
    }
}

public sealed class RepairLateClaimEntryConfiguration : IEntityTypeConfiguration<RepairLateClaimEntry>
{
    public void Configure(EntityTypeBuilder<RepairLateClaimEntry> builder)
    {
        builder.ToTable("RepairLateClaimEntries", table =>
        {
            table.HasCheckConstraint("CK_RepairLateClaimEntries_Json", "ISJSON([PayloadJson])=1 AND ISJSON([SourceFactsJson])=1");
            table.HasCheckConstraint("CK_RepairLateClaimEntries_Kind", "[Kind] IN ('CREATED','SUBMITTED','REQUEST_SUPPLEMENT','REJECT','ACCEPT_RESULT')");
            table.HasTrigger("TR_RepairLateClaimEntries_Immutable");
            table.HasTrigger("TR_RepairLateClaimEntries_Scope");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).IsUnicode(false).HasMaxLength(32);
        builder.Property(x => x.Reason).HasMaxLength(2000);
        builder.Property(x => x.ContentHash).IsUnicode(false).HasMaxLength(64);
        builder.HasIndex(x => new { x.ClaimId, x.PreviousEntryId }).IsUnique().HasFilter(null);
        builder.HasOne<RepairLateClaim>().WithMany().HasForeignKey(x => x.ClaimId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairLateClaimEntry>().WithMany().HasForeignKey(x => x.PreviousEntryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OfflineOperationBinding>().WithMany().HasForeignKey(x => x.FinishBindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OfflineSyncBatch>().WithMany().HasForeignKey(x => x.FinishBatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OfflineOperationAdmission>().WithMany().HasForeignKey(x => x.FinishAdmissionId).OnDelete(DeleteBehavior.Restrict);
    }
}
