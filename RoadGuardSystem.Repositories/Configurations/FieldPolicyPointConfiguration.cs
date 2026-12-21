using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Identity;
namespace RoadGuardSystem.Repositories.Configurations;

public sealed class FieldPolicySetRevisionConfiguration : IEntityTypeConfiguration<FieldPolicySetRevision>
{
    public void Configure(EntityTypeBuilder<FieldPolicySetRevision> builder)
    {
        builder.ToTable("FieldPolicySetRevisions", t =>
        {
            t.HasTrigger("TR_FieldPolicySetRevisions_Immutable");
            t.HasCheckConstraint("CK_FieldPolicySet_Validity", "[EffectiveTo]>[EffectiveFrom] AND [EffectiveTo]>[PublishedAt]");
            t.HasCheckConstraint("CK_FieldPolicySet_Rules", "ISJSON([RulesJson])=1");
        });
        builder.HasKey(x => x.Id); builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(2000).IsRequired();
        builder.Property(x => x.RulesJson).IsRequired();
        builder.Property(x => x.RevocationReason).HasMaxLength(2000);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.ProjectId, x.PublishedAt, x.Id });
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.PublishedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RevokedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class FieldPolicyTaskIntentConfiguration : IEntityTypeConfiguration<FieldPolicyTaskIntent>
{
    public void Configure(EntityTypeBuilder<FieldPolicyTaskIntent> builder)
    {
        builder.ToTable("FieldPolicyTaskIntents", t =>
        {
            t.HasTrigger("TR_FieldPolicyTaskIntents_Immutable");
            t.HasCheckConstraint("CK_FieldPolicyTaskIntent_Mode", "([Mode]='MEASURE_ONLY' AND [PolicySetId] IS NULL) OR ([Mode]='POLICY_CONDITIONAL_REPAIR' AND [PolicySetId] IS NOT NULL)");
        });
        builder.HasKey(x => x.TaskId); builder.Property(x => x.TaskId).ValueGeneratedNever();
        builder.Property(x => x.Mode).HasMaxLength(32).IsUnicode(false).IsRequired();
        builder.HasIndex(x => new { x.ProjectId, x.PolicySetId });
        builder.HasOne<FieldInspectionTask>().WithOne().HasForeignKey<FieldPolicyTaskIntent>(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldPolicySetRevision>().WithMany().HasForeignKey(x => x.PolicySetId).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class FieldPolicyPointExecutionConfiguration : IEntityTypeConfiguration<FieldPolicyPointExecution>
{
    public void Configure(EntityTypeBuilder<FieldPolicyPointExecution> builder)
    {
        builder.ToTable("FieldPolicyPointExecutions", t =>
        {
            t.HasTrigger("TR_FieldPolicyPointExecutions_Context");
            t.HasCheckConstraint("CK_FieldPolicyPoint_Subject", "([SubjectKind]='ASSIGNED_DEFECT' AND [DefectId] IS NOT NULL AND [SourceId] IS NULL) OR ([SubjectKind]='DISCOVERED_SOURCE' AND [SourceId] IS NOT NULL AND [SourceId]=[Id])");
            t.HasCheckConstraint("CK_FieldPolicyPoint_Mode", "([AssignmentMode]='MEASURE_ONLY' AND [PolicySetId] IS NULL) OR ([AssignmentMode]='POLICY_CONDITIONAL_REPAIR' AND [PolicySetId] IS NOT NULL)");
            t.HasCheckConstraint("CK_FieldPolicyPoint_State", "[State] IN ('RECORDED','ASSESSED','IN_PROGRESS','FINISHED','PENDING_REVIEW','SUPPLEMENT_REQUIRED','CONFIRMED','INCIDENT_REVIEW','NORMAL_REQUIRED','SOURCE_REJECTED','NORMAL_REFERRED')");
            t.HasCheckConstraint("CK_FieldPolicyPoint_Window", "([StartedAt] IS NULL AND [StartOriginId] IS NULL AND [OriginalStartedAt] IS NULL AND [WindowExpiresAt] IS NULL AND [ParentStartOriginId] IS NULL) OR ([StartedAt] IS NOT NULL AND [StartOriginId] IS NOT NULL AND [OriginalStartedAt] IS NOT NULL AND [WindowExpiresAt] IS NOT NULL AND [ParentStartOriginId] IS NOT NULL AND [StartedAt]>=[OriginalStartedAt] AND [StartedAt]<[WindowExpiresAt] AND [WindowExpiresAt]<=DATEADD(hour,24,[OriginalStartedAt]))");
            t.HasCheckConstraint("CK_FieldPolicyPoint_Finish", "([FinishedAt] IS NULL AND [FinishOriginId] IS NULL) OR ([FinishedAt]>=[StartedAt] AND [StartedAt] IS NOT NULL AND [FinishOriginId] IS NOT NULL)");
            t.HasCheckConstraint("CK_FieldPolicyPoint_Confirm", "([State]='CONFIRMED' AND [ConfirmedAt] IS NOT NULL AND [LatestReviewId] IS NOT NULL AND [LatestSubmissionId] IS NOT NULL AND [FinishedAt] IS NOT NULL AND [DefectId] IS NOT NULL AND [ConfirmedAt]>=[FinishedAt]) OR ([State]<>'CONFIRMED' AND [ConfirmedAt] IS NULL)");
        });
        builder.HasKey(x => x.Id); builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.SubjectKind).HasMaxLength(32).IsUnicode(false);
        builder.Property(x => x.AssignmentMode).HasMaxLength(32).IsUnicode(false);
        builder.Property(x => x.State).HasMaxLength(32).IsUnicode(false);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.ProjectId, x.ParentTaskId, x.Id });
        builder.HasIndex(x => new { x.ProjectId, x.ParentTaskId, x.AssignmentId, x.CrewId, x.DefectId })
            .IsUnique().HasFilter("[SubjectKind]='ASSIGNED_DEFECT'");
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionTask>().WithMany().HasForeignKey(x => x.ParentTaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionAssignment>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CrewId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldDiscovery>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldPolicySetRevision>().WithMany().HasForeignKey(x => x.PolicySetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldTaskStartOrigin>().WithMany().HasForeignKey(x => x.ParentStartOriginId).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class FieldPolicyPointEntryConfiguration : IEntityTypeConfiguration<FieldPolicyPointEntry>
{
    public void Configure(EntityTypeBuilder<FieldPolicyPointEntry> builder)
    {
        builder.ToTable("FieldPolicyPointEntries", t =>
        {
            t.HasTrigger("TR_FieldPolicyPointEntries_Immutable");
            t.HasTrigger("TR_FieldPolicyPointEntries_Context");
            t.HasCheckConstraint("CK_FieldPolicyPointEntry_Json", "ISJSON([PayloadJson])=1 AND LEN([ContentHash])=64");
        });
        builder.HasKey(x => x.Id); builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(48).IsUnicode(false).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(x => x.PayloadJson).IsRequired();
        builder.HasIndex(x => new { x.ProjectId, x.OriginId }).IsUnique();
        builder.HasIndex(x => new { x.PointId, x.RecordedAt, x.Id });
        builder.HasOne<FieldPolicyPointExecution>().WithMany().HasForeignKey(x => new { x.PointId, x.ProjectId })
            .HasPrincipalKey(x => new { x.Id, x.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
    }
}
