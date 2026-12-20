using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class FieldRepairPointConfiguration : IEntityTypeConfiguration<FieldRepairPoint>
{
    public void Configure(EntityTypeBuilder<FieldRepairPoint> builder)
    {
        builder.ToTable("FieldRepairPoints", table =>
        {
            table.HasTrigger("TR_FieldRepairPoints_Context");
            table.HasTrigger("TR_FieldRepairPoints_Disposition");
            table.HasCheckConstraint("CK_FieldRepairPoints_State", "[State] IN ('RECORDED','ASSESSED','IN_PROGRESS','FINISHED','PENDING_REVIEW','SUPPLEMENT_REQUIRED','CONFIRMED','INCIDENT_REVIEW','NORMAL_REQUIRED','SOURCE_REJECTED') AND [RuleVersion]=2");
            table.HasCheckConstraint("CK_FieldRepairPoints_Window", "([StartedAt] IS NULL AND [StartOriginId] IS NULL AND [ParentStartOriginId] IS NULL AND [OriginalWindowStartedAt] IS NULL AND [OriginalWindowExpiresAt] IS NULL) OR ([StartedAt] IS NOT NULL AND [StartOriginId] IS NOT NULL AND [ParentStartOriginId] IS NOT NULL AND [OriginalWindowStartedAt] IS NOT NULL AND [OriginalWindowExpiresAt] IS NOT NULL AND [StartedAt]>=[OriginalWindowStartedAt] AND [StartedAt]<[OriginalWindowExpiresAt] AND [OriginalWindowExpiresAt]<=DATEADD(hour,24,[OriginalWindowStartedAt]))");
            table.HasCheckConstraint("CK_FieldRepairPoints_Finish", "([FinishedAt] IS NULL AND [FinishOriginId] IS NULL) OR ([StartedAt] IS NOT NULL AND [FinishedAt]>=[StartedAt] AND [FinishOriginId] IS NOT NULL)");
            table.HasCheckConstraint("CK_FieldRepairPoints_Confirmation", "([State]='CONFIRMED' AND [ConfirmedAt] IS NOT NULL AND [ConfirmedBy] IS NOT NULL AND [ConfirmedDefectId] IS NOT NULL AND [LatestSubmissionId] IS NOT NULL AND [FinishedAt] IS NOT NULL AND [ConfirmedAt]>=[FinishedAt]) OR ([State]<>'CONFIRMED' AND [ConfirmedAt] IS NULL AND [ConfirmedBy] IS NULL AND [ConfirmedDefectId] IS NULL)");
        });
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.State).IsRequired().IsUnicode(false).HasMaxLength(32);
        builder.Property(row => row.RowVersion).IsRowVersion();
        builder.HasIndex(row => new { row.ProjectId, row.State, row.Id });
        builder.HasIndex(row => new { row.ParentTaskId, row.ParentAssignmentId, row.Id });
        builder.HasOne<FieldDiscovery>().WithOne().HasForeignKey<FieldRepairPoint>(row => new
        { row.Id, row.ProjectId, row.ParentTaskId, row.ParentAssignmentId, row.CrewId })
            .HasPrincipalKey<FieldDiscovery>(row => new
            { row.Id, row.ProjectId, row.ParentTaskId, row.ParentAssignmentId, row.CrewId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(row => row.ConfirmedDefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(row => row.ConfirmedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldTaskStartOrigin>().WithMany().HasForeignKey(row => row.ParentStartOriginId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldRepairPointEntry>().WithMany().HasForeignKey(row => new { row.LatestAssessmentId, row.Id, row.ProjectId })
            .HasPrincipalKey(row => new { row.Id, row.PointId, row.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldRepairPointEntry>().WithMany().HasForeignKey(row => new { row.LatestSubmissionId, row.Id, row.ProjectId })
            .HasPrincipalKey(row => new { row.Id, row.PointId, row.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(row => new { row.ProjectId, row.StartOriginId }).IsUnique().HasFilter("[StartOriginId] IS NOT NULL");
        builder.HasIndex(row => new { row.ProjectId, row.FinishOriginId }).IsUnique().HasFilter("[FinishOriginId] IS NOT NULL");
    }
}

public sealed class FieldRepairPointEntryConfiguration : IEntityTypeConfiguration<FieldRepairPointEntry>
{
    public void Configure(EntityTypeBuilder<FieldRepairPointEntry> builder)
    {
        builder.ToTable("FieldRepairPointEntries", table =>
        {
            table.HasTrigger("TR_FieldRepairPointEntries_Immutable");
            table.HasTrigger("TR_FieldRepairPointEntries_Context");
            table.HasCheckConstraint("CK_FieldRepairPointEntries_Payload", "ISJSON([PayloadJson])=1 AND [Kind] IN ('ASSESSMENT','START','FINISH','SUBMISSION','REVIEWED','SUPPLEMENT_REQUIRED','CONFIRMED','INCIDENT','STOP_ORDER','RESULT_REJECTED','DISPOSITION')");
        });
        builder.HasKey(row => row.Id); builder.Property(row => row.Id).ValueGeneratedNever();
        builder.HasAlternateKey(row => new { row.Id, row.PointId, row.ProjectId });
        builder.Property(row => row.Kind).IsRequired().IsUnicode(false).HasMaxLength(32);
        builder.Property(row => row.PayloadJson).IsRequired().HasMaxLength(131072);
        builder.Property(row => row.ContentHash).IsRequired().IsUnicode(false).HasMaxLength(64);
        builder.HasIndex(row => new { row.ProjectId, row.OriginId }).IsUnique();
        builder.HasIndex(row => new { row.PointId, row.RecordedAt, row.Id });
        builder.HasOne<FieldRepairPoint>().WithMany().HasForeignKey(row => new { row.PointId, row.ProjectId })
            .HasPrincipalKey(row => new { row.Id, row.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(row => row.ActorId).OnDelete(DeleteBehavior.Restrict);
    }
}
