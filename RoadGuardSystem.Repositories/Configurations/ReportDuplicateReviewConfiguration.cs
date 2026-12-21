using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RoadGuardSystem.BusinessObjects.Reports;

namespace RoadGuardSystem.Repositories.Configurations;

public sealed class ReportDuplicateScanWorkConfiguration : IEntityTypeConfiguration<ReportDuplicateScanWork>
{
    public void Configure(EntityTypeBuilder<ReportDuplicateScanWork> builder)
    {
        builder.ToTable("ReportDuplicateScanWork");
        builder.HasKey(row => new { row.ProjectId, row.ReportId });
        builder.Property(row => row.LastCode).HasMaxLength(40);
        builder.HasIndex(row => new { row.AvailableAt, row.ProjectId, row.ReportId });
    }
}

public sealed class ReportDuplicateSuggestionConfiguration : IEntityTypeConfiguration<ReportDuplicateSuggestion>
{
    public void Configure(EntityTypeBuilder<ReportDuplicateSuggestion> builder)
    {
        builder.ToTable("ReportDuplicateSuggestions");
        builder.HasKey(row => row.Id);
        builder.HasIndex(row => new { row.ProjectId, row.ReportAId, row.ReportBId }).IsUnique();
        builder.HasIndex(row => new { row.ProjectId, row.CreatedAt, row.Id });
        builder.HasIndex(row => new { row.ProjectId, row.ReportBId });
        builder.Property(row => row.SourceReportVersion).HasColumnType("binary(8)");
        builder.Property(row => row.CandidateReportVersion).HasColumnType("binary(8)");
        builder.Property(row => row.AlgorithmVersion).HasMaxLength(40);
    }
}
