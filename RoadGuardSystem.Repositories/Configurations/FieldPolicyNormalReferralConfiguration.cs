using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Identity;
namespace RoadGuardSystem.Repositories.Configurations;

public sealed class FieldPolicyNormalReferralConfiguration : IEntityTypeConfiguration<FieldPolicyNormalReferral>
{
    public void Configure(EntityTypeBuilder<FieldPolicyNormalReferral> builder)
    {
        builder.ToTable("FieldPolicyNormalReferrals", t =>
        {
            t.HasTrigger("TR_FieldPolicyNormalReferrals_Context");
            t.HasCheckConstraint("CK_FieldPolicyReferral_State", "[State] IN ('PENDING_REVIEW','ACCEPTED','SUPPLEMENT_REQUIRED','REJECTED')");
            t.HasCheckConstraint("CK_FieldPolicyReferral_Review", "([State]='PENDING_REVIEW' AND [ReviewedBy] IS NULL AND [ReviewedAt] IS NULL AND [ReviewReason] IS NULL) OR ([State]<>'PENDING_REVIEW' AND [ReviewedBy] IS NOT NULL AND [ReviewedAt]>=[SubmittedAt] AND [ReviewReason] IS NOT NULL)");
            t.HasCheckConstraint("CK_FieldPolicyReferral_Accepted", "[State]<>'ACCEPTED' OR [DefectId] IS NOT NULL");
        });
        builder.HasKey(x => x.Id); builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.SubjectVersion).HasMaxLength(256).IsUnicode(false).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(x => x.State).HasMaxLength(32).IsUnicode(false).IsRequired();
        builder.Property(x => x.ReviewReason).HasMaxLength(2000);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.ProjectId, x.OriginId }).IsUnique();
        builder.HasIndex(x => new { x.ProjectId, x.PointId, x.AssessmentId }).IsUnique();
        builder.HasIndex(x => new { x.ProjectId, x.State, x.Id });
        builder.HasOne<FieldPolicyPointExecution>().WithMany().HasForeignKey(x => new { x.PointId, x.ProjectId })
            .HasPrincipalKey(x => new { x.Id, x.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldPolicyPointEntry>().WithMany().HasForeignKey(x => x.AssessmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.SubmittedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ReviewedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FieldPolicyNormalPlanSourceConfiguration : IEntityTypeConfiguration<FieldPolicyNormalPlanSource>
{
    public void Configure(EntityTypeBuilder<FieldPolicyNormalPlanSource> builder)
    {
        builder.ToTable("FieldPolicyNormalPlanSources", t => t.HasTrigger("TR_FieldPolicyNormalPlanSources_Immutable"));
        builder.HasKey(x => x.ItemId); builder.Property(x => x.ItemId).ValueGeneratedNever();
        builder.Property(x => x.MeasuredSourceVersion).HasMaxLength(24).IsUnicode(false).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.HasOne<RepairItem>().WithOne().HasForeignKey<FieldPolicyNormalPlanSource>(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldPolicyNormalReferral>().WithMany().HasForeignKey(x => x.MeasuredSourceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ProposedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
