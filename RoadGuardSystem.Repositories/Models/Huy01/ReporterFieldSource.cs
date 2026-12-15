using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace RoadGuardSystem.Repositories.Models.Huy01;

public sealed class ReporterFieldSource
{
    public Guid Id { get; init; }
    public Guid PointId { get; init; }
    public Guid RouteId { get; init; }
    public Guid TaskId { get; init; }
    public Guid AssignmentId { get; init; }
    public int Round { get; init; }
    public Guid? ResultId { get; set; }
    public string? Outcome { get; set; }
    public string? Reason { get; set; }
    public string State { get; set; } = "ASSIGNED";
    public string EvidenceJson { get; set; } = "[]";
    public string Kind { get; set; } = "VERIFICATION";
    public long Revision { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
}

public sealed class ReporterFieldSourceConfiguration : IEntityTypeConfiguration<ReporterFieldSource>
{
    public void Configure(EntityTypeBuilder<ReporterFieldSource> builder)
    {
        builder.ToTable("ReporterFieldSources", "dbo", table => table.ExcludeFromMigrations());
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Revision).UseIdentityColumn();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.Property(x => x.Outcome).HasMaxLength(32);
        builder.Property(x => x.Reason).HasMaxLength(1000);
        builder.Property(x => x.State).HasMaxLength(32);
        builder.Property(x => x.Kind).HasMaxLength(32);
        builder.HasIndex(x => new { x.PointId, x.TaskId, x.AssignmentId, x.Round }).IsUnique();
        builder.HasIndex(x => x.ResultId).IsUnique().HasFilter("[ResultId] IS NOT NULL");
        builder.HasOne<ReporterVerificationPoint>().WithMany().HasForeignKey(x => x.PointId).OnDelete(DeleteBehavior.Restrict);
    }
}
