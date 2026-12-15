using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class PointDefectLinkConfiguration : IEntityTypeConfiguration<PointDefectLink>
{
    public void Configure(EntityTypeBuilder<PointDefectLink> builder)
    {
        builder.ToTable("PointDefectLinks", "dbo", table =>
        {
            table.ExcludeFromMigrations(); // Managed by RC4-BE-B4.schema.sql.
            table.HasCheckConstraint("CK_PointDefectLinks_Action", "[Action] IN ('CREATE','LINK','SPLIT')");
            table.HasCheckConstraint("CK_PointDefectLinks_Evidence", "ISJSON([EvidenceFileIdsJson])=1");
            table.HasCheckConstraint("CK_PointDefectLinks_Period", "[EndedAt] IS NULL OR [EndedAt] >= [CreatedAt]");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.SourceVersion).HasMaxLength(256);
        builder.Property(x => x.Action).HasMaxLength(16);
        builder.Property(x => x.Reason).HasMaxLength(1000);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => x.PointId).IsUnique().HasDatabaseName("UX_PointDefectLinks_Active").HasFilter("[EndedAt] IS NULL");
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReporterVerificationPoint>().WithMany().HasForeignKey(x => x.PointId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<IncidentCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.RouteId, x.DefectId }).HasDatabaseName("IX_PointDefectLinks_Route");
        builder.HasOne<Defect>().WithMany().HasForeignKey(x => x.DefectId).OnDelete(DeleteBehavior.Restrict);
    }
}
