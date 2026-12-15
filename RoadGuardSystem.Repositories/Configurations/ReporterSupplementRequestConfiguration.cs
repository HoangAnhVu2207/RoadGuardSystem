using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class ReporterSupplementRequestConfiguration : IEntityTypeConfiguration<ReporterSupplementRequest>
{
    public void Configure(EntityTypeBuilder<ReporterSupplementRequest> builder)
    {
        builder.ToTable("ReporterSupplementRequests", "dbo", table =>
        {
            table.ExcludeFromMigrations(); // Managed by RC4-BE-B4.schema.sql.
            table.HasCheckConstraint(
                "CK_ReporterSupplementRequests_Fulfillment",
                "([FulfilledAt] IS NULL AND [SupplementId] IS NULL) OR ([FulfilledAt] IS NOT NULL AND [SupplementId] IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ReasonCode).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Message).HasMaxLength(1000).IsRequired();
        builder.HasIndex(x => x.ReportId).IsUnique().HasFilter("[FulfilledAt] IS NULL")
            .HasDatabaseName("UX_ReporterSupplementRequests_Open");
        builder.HasOne<IncidentCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReportSupplement>().WithMany().HasForeignKey(x => new { x.SupplementId, x.ReportId })
            .HasPrincipalKey(x => new { x.Id, x.ReportId }).OnDelete(DeleteBehavior.Restrict);
    }
}
