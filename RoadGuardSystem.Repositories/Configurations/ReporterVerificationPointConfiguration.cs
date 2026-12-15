using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class ReporterVerificationPointConfiguration : IEntityTypeConfiguration<ReporterVerificationPoint>
{
    public void Configure(EntityTypeBuilder<ReporterVerificationPoint> builder)
    {
        builder.ToTable("ReporterVerificationPoints", "dbo", table =>
        {
            table.ExcludeFromMigrations(); // Managed by RC4-BE-B4.schema.sql.
            table.HasCheckConstraint(
                "CK_ReporterVerificationPoints_Location",
                "Latitude BETWEEN -90 AND 90 AND Longitude BETWEEN -180 AND 180 AND AccuracyMeters BETWEEN 0 AND 60");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ReportVersion).HasMaxLength(512).IsRequired();
        builder.Property(x => x.Latitude).HasPrecision(10, 7);
        builder.Property(x => x.Longitude).HasPrecision(10, 7);
        builder.Property(x => x.AccuracyMeters).HasPrecision(10, 3);
        builder.HasIndex(x => new { x.CaseId, x.ReportId, x.EvidenceId }).IsUnique();
        builder.HasIndex(x => new { x.ProjectId, x.Id }).HasDatabaseName("IX_ReporterVerificationPoints_Project");
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<IncidentCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RoadSectionVersion>().WithMany().HasForeignKey(x => x.RoadSectionVersionId).OnDelete(DeleteBehavior.Restrict);
    }
}
