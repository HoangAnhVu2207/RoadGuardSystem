using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class FieldPointGrantCapabilityConfiguration : IEntityTypeConfiguration<FieldPointGrantCapability>
{
    public void Configure(EntityTypeBuilder<FieldPointGrantCapability> builder)
    {
        builder.ToTable("FieldPointGrantCapabilities", t => t.HasTrigger("TR_FieldPointGrantCapabilities_Immutable"));
        builder.HasKey(x => x.GrantId); builder.Property(x => x.GrantId).ValueGeneratedNever();
        builder.HasIndex(x => new { x.ProjectId, x.TaskId, x.AssignmentId });
        builder.HasOne<FieldDiscoveryGrant>().WithOne().HasForeignKey<FieldPointGrantCapability>(x => x.GrantId).OnDelete(DeleteBehavior.Restrict);
    }
}
