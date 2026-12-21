using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class NormalRepairLotConfiguration : IEntityTypeConfiguration<NormalRepairLot>, IEntityTypeConfiguration<NormalRepairLotMember>
{
    public void Configure(EntityTypeBuilder<NormalRepairLot> builder)
    {
        builder.ToTable("NormalRepairLots", t =>
        {
            t.HasTrigger("TR_NormalRepairLots_History");
            t.HasCheckConstraint("CK_NormalRepairLots_State", """
                [Revision]>0 AND ISJSON([Snapshot])=1 AND (
                ([State]='PENDING_APPROVAL' AND [ReviewedBy] IS NULL AND [GroupId] IS NULL AND [IntentId] IS NULL) OR
                ([State]='REVISION_REQUIRED' AND [ReviewedBy] IS NOT NULL AND [GroupId] IS NULL AND [IntentId] IS NULL) OR
                ([State]='READY_TO_DISPATCH' AND [ReviewedBy] IS NOT NULL AND [GroupId] IS NOT NULL AND [IntentId] IS NULL) OR
                ([State]='DISPATCHED' AND [ReviewedBy] IS NOT NULL AND [GroupId] IS NOT NULL AND [IntentId] IS NOT NULL))
                """);
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.Property(x => x.State).HasMaxLength(32).IsUnicode(false);
        builder.HasIndex(x => new { x.LotId, x.Revision }).IsUnique();
        builder.HasIndex(x => new { x.ProjectId, x.BatchId });
        builder.HasIndex(x => x.GroupId).IsUnique();
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MeasurementBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<NormalDispatchGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<NormalGroupDispatchIntent>().WithMany().HasForeignKey(x => x.IntentId).OnDelete(DeleteBehavior.Restrict);
    }
    public void Configure(EntityTypeBuilder<NormalRepairLotMember> builder)
    {
        builder.ToTable("NormalRepairLotMembers", t => t.HasTrigger("TR_NormalRepairLotMembers_History"));
        builder.HasKey(x => new { x.RevisionId, x.BatchItemId });
        builder.HasIndex(x => x.DefectId).IsUnique().HasFilter("[Reserved]=1");
        builder.HasIndex(x => new { x.RevisionId, x.ItemId }).IsUnique();
        builder.HasOne<NormalRepairLot>().WithMany().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MeasurementBatchItem>().WithMany().HasForeignKey(x => x.BatchItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RepairItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
    }
}
