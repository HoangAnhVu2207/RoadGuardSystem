using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Projects;
namespace RoadGuardSystem.Repositories.Configurations;

public sealed class DefectGroupConfiguration : IEntityTypeConfiguration<DefectGroup>
{
    public void Configure(EntityTypeBuilder<DefectGroup> builder)
    {
        builder.ToTable("DefectGroups");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.Id });
    }
}
public sealed class DefectGroupMemberConfiguration : IEntityTypeConfiguration<DefectGroupMember>
{
    public void Configure(EntityTypeBuilder<DefectGroupMember> builder)
    {
        builder.ToTable("DefectGroupMembers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DefectVersionAtAdd).HasMaxLength(200).IsRequired();
        builder.Property(x => x.RemovalReason).HasMaxLength(2000);
        builder.HasOne<DefectGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AddedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.GroupId, x.DefectId }).IsUnique().HasFilter("[RemovedAt] IS NULL");
    }
}
public sealed class MeasurementBatchConfiguration : IEntityTypeConfiguration<MeasurementBatch>
{
    public void Configure(EntityTypeBuilder<MeasurementBatch> builder)
    {
        builder.ToTable("MeasurementBatches", table => table.HasTrigger("TR_MeasurementBatches_Immutable"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Instructions).HasMaxLength(2000);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<DefectGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MeasurementBatch>().WithMany().HasForeignKey(x => x.ParentBatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssignedCrewId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.Id });
        builder.HasIndex(x => new { x.GroupId, x.Id });
    }
}
public sealed class MeasurementBatchItemConfiguration : IEntityTypeConfiguration<MeasurementBatchItem>
{
    public void Configure(EntityTypeBuilder<MeasurementBatchItem> builder)
    {
        builder.ToTable("MeasurementBatchItems", table => table.HasTrigger("TR_MeasurementBatchItems_Immutable"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DefectVersionAtDispatch).HasMaxLength(200).IsRequired();
        builder.HasOne<MeasurementBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FieldInspectionTask>().WithMany().HasForeignKey(x => x.FieldTaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.BatchId, x.DefectId }).IsUnique();
        builder.HasIndex(x => x.FieldTaskId).IsUnique();
    }
}
public sealed class DefectGroupHistoryConfiguration : IEntityTypeConfiguration<DefectGroupHistory>
{
    public void Configure(EntityTypeBuilder<DefectGroupHistory> builder)
    {
        builder.ToTable("DefectGroupHistory", table => table.HasTrigger("TR_DefectGroupHistory_Immutable"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).HasMaxLength(100).IsRequired();
        builder.Property(x => x.PayloadJson).HasMaxLength(16000).IsRequired();
        builder.HasOne<DefectGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MeasurementBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.GroupId, x.Id });
        builder.HasIndex(x => new { x.BatchId, x.Id });
    }
}
