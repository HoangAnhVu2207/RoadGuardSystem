using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class NormalGroupingContextConfiguration : IEntityTypeConfiguration<NormalGroupingContext>
{
    public void Configure(EntityTypeBuilder<NormalGroupingContext> builder)
    {
        builder.ToTable("NormalGroupingContexts", t =>
        {
            t.HasTrigger("TR_NormalGroupingContexts_Immutable");
            t.HasCheckConstraint("CK_NormalGroupingContext_Source", "([SourceSubmissionId] IS NOT NULL AND [MeasuredSourceId] IS NULL AND [MeasuredSourceVersion] IS NULL) OR ([SourceSubmissionId] IS NULL AND [MeasuredSourceId] IS NOT NULL AND [MeasuredSourceVersion] IS NOT NULL)");
        });
        builder.Property(x => x.MeasuredSourceVersion).HasMaxLength(24).IsUnicode(false);
        builder.HasOne<FieldPolicyNormalReferral>().WithMany().HasForeignKey(x => x.MeasuredSourceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasKey(x => x.Id); builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasAlternateKey(x => new { x.Id, x.ProjectId, x.ItemId, x.PackageId, x.DefectId });
        builder.HasIndex(x => new { x.ItemId, x.Revision }).IsUnique();
        builder.Property(x => x.SourceHash).HasMaxLength(64).IsUnicode(false);
        builder.Property(x => x.ApprovedPlanHash).HasMaxLength(64).IsUnicode(false);
        builder.Property(x => x.RoadPart).HasMaxLength(80).IsUnicode(false);
        builder.Property(x => x.MethodCode).HasMaxLength(80).IsUnicode(false);
        builder.Property(x => x.ChainageMeters).HasPrecision(16, 3);
        builder.HasOne<RepairItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionSubmission>().WithMany().HasForeignKey(x => x.SourceSubmissionId).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class NormalDispatchGroupConfiguration : IEntityTypeConfiguration<NormalDispatchGroup>
{
    public void Configure(EntityTypeBuilder<NormalDispatchGroup> builder)
    {
        builder.ToTable("NormalDispatchGroups", t =>
        {
            t.HasTrigger("TR_NormalDispatchGroups_History");
            t.HasCheckConstraint("CK_NormalDispatchGroups_State", "[State] IN ('PLANNED','COMPLETED','CANCELLED')");
        });
        builder.HasKey(x => x.Id); builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasAlternateKey(x => new { x.Id, x.ProjectId });
        builder.Property(x => x.Name).IsRequired().HasMaxLength(200);
        builder.Property(x => x.State).IsRequired().HasMaxLength(32).IsUnicode(false);
        builder.Property(x => x.ClosureReason).HasMaxLength(1000);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.ProjectId, x.CreatedAt, x.Id });
    }
}
public sealed class NormalDispatchGroupMemberConfiguration : IEntityTypeConfiguration<NormalDispatchGroupMember>
{
    public void Configure(EntityTypeBuilder<NormalDispatchGroupMember> builder)
    {
        builder.ToTable("NormalDispatchGroupMembers", t => t.HasTrigger("TR_NormalDispatchGroupMembers_History"));
        builder.HasKey(x => new { x.GroupId, x.ItemId });
        builder.HasIndex(x => x.ItemId).IsUnique().HasFilter("[ActiveReservation]=1");
        builder.HasOne<NormalDispatchGroup>().WithMany().HasForeignKey(x => new { x.GroupId, x.ProjectId })
            .HasPrincipalKey(x => new { x.Id, x.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<NormalGroupingContext>().WithMany().HasForeignKey(x => new { x.ContextId, x.ProjectId, x.ItemId, x.PackageId, x.DefectId })
            .HasPrincipalKey(x => new { x.Id, x.ProjectId, x.ItemId, x.PackageId, x.DefectId }).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class NormalGroupDispatchIntentConfiguration : IEntityTypeConfiguration<NormalGroupDispatchIntent>
{
    public void Configure(EntityTypeBuilder<NormalGroupDispatchIntent> builder)
    {
        builder.ToTable("NormalGroupDispatchIntents", t => t.HasTrigger("TR_NormalGroupDispatchIntents_Immutable"));
        builder.HasKey(x => x.Id); builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RequestJson).IsRequired().HasMaxLength(524288);
        builder.HasOne<NormalDispatchGroup>().WithMany().HasForeignKey(x => new { x.GroupId, x.ProjectId })
            .HasPrincipalKey(x => new { x.Id, x.ProjectId }).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class NormalGroupDispatchStepConfiguration : IEntityTypeConfiguration<NormalGroupDispatchStep>
{
    public void Configure(EntityTypeBuilder<NormalGroupDispatchStep> builder)
    {
        builder.ToTable("NormalGroupDispatchSteps", t => t.HasTrigger("TR_NormalGroupDispatchSteps_History")); builder.HasKey(x => new { x.IntentId, x.ItemId });
        builder.Property(x => x.State).HasMaxLength(32).IsUnicode(false); builder.Property(x => x.Code).HasMaxLength(120).IsUnicode(false);
        builder.HasOne<NormalGroupDispatchIntent>().WithMany().HasForeignKey(x => x.IntentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
    }
}
