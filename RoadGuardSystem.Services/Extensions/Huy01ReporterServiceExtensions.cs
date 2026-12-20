using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.Services.Implementations.Reports;
using RoadGuardSystem.Services.Reports;

namespace RoadGuardSystem.Services.Extensions;

public static class Huy01ReporterServiceExtensions
{
    public static IServiceCollection AddHuy01ReporterIntakeServices(this IServiceCollection services)
    {
        services.TryAddScoped<IReporterReportService, ReporterReportService>();
        return services;
    }

    public static IServiceCollection AddHuy01ReporterCaseServices(this IServiceCollection services)
    {
        services.AddHuy01ReporterIntakeServices();
        services.TryAddScoped<RoadGuardSystem.Services.Cases.IPublicPublicationService, RoadGuardSystem.Services.Implementations.Cases.PublicPublicationService>();
        services.TryAddScoped<IReporterLifecycleService, ReporterLifecycleService>();
        services.TryAddScoped<RoadGuardSystem.Services.Cases.ICaseWorkflowService, RoadGuardSystem.Services.Implementations.Cases.CaseWorkflowService>();
        services.TryAddScoped<RoadGuardSystem.Services.Cases.ICaseReportDetailsService, RoadGuardSystem.Services.Implementations.Cases.CaseReportDetailsService>();
        services.TryAddScoped<RoadGuardSystem.Services.Cases.IRoutingMapService, RoadGuardSystem.Services.Implementations.Cases.RoutingMapService>();
        services.TryAddSingleton<RoadGuardSystem.Repositories.Cases.IRoutingCursorCodec>(provider =>
            new RoadGuardSystem.Services.Implementations.Cases.RoutingCursorCodec(provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<RoadGuardSystem.Services.Options.JwtOptions>>().Value));
        return services;
    }

    public static IServiceCollection AddHuy01ReporterServices(this IServiceCollection services)
    {
        services.AddHuy01ReporterCaseServices();
        services.TryAddScoped<RoadGuardSystem.Services.Implementations.Inspections.DefectGroupService>();
        services.TryAddScoped<RoadGuardSystem.Services.Inspections.IDefectGroupService>(provider => provider.GetRequiredService<RoadGuardSystem.Services.Implementations.Inspections.DefectGroupService>());
        services.TryAddScoped<RoadGuardSystem.Services.Web.WebCoordinationService>();
        services.TryAddScoped<RoadGuardSystem.Services.Defects.ICandidateDecisionService, RoadGuardSystem.Services.Implementations.Defects.CandidateDecisionService>();
        services.TryAddScoped<RoadGuardSystem.Services.Candidates.ICandidateMatchingService, RoadGuardSystem.Services.Implementations.Defects.CandidateMatchingService>();
        services.TryAddScoped<RoadGuardSystem.Services.Candidates.IReportMatchingLocationService, RoadGuardSystem.Services.Implementations.Defects.ReportMatchingLocationService>();
        services.TryAddScoped<RoadGuardSystem.Services.Candidates.IReportPossibleMatchesService, RoadGuardSystem.Services.Implementations.Defects.ReportPossibleMatchesService>();
        services.TryAddScoped<RoadGuardSystem.Services.Candidates.IReportDuplicateReviewService, RoadGuardSystem.Services.Implementations.Defects.ReportDuplicateReviewService>();
        services.TryAddScoped<RoadGuardSystem.Services.Implementations.Defects.ReportDuplicateScanService>();
        services.TryAddScoped<RoadGuardSystem.Services.Implementations.Devices.DroneRegistryService>();
        services.TryAddScoped<RoadGuardSystem.Services.Implementations.Defects.DefectTypeAdminService>();
        services.TryAddScoped<RoadGuardSystem.Services.Defects.IDefectWorkflowService, RoadGuardSystem.Services.Implementations.Defects.DefectWorkflowService>();
        services.TryAddScoped<RoadGuardSystem.Services.Labels.ITrainingLabelService, RoadGuardSystem.Services.Implementations.Labels.TrainingLabelService>();
        services.TryAddScoped<RoadGuardSystem.Services.Implementations.Labels.TrainingLabelExportReader>();
        services.TryAddScoped<RoadGuardSystem.Services.Integration.IApprovedTrainingLabelReader>(provider => provider.GetRequiredService<RoadGuardSystem.Services.Implementations.Labels.TrainingLabelExportReader>());
        services.TryAddScoped<RoadGuardSystem.Services.Integration.ITrainingSourceAccessReader>(provider => provider.GetRequiredService<RoadGuardSystem.Services.Implementations.Labels.TrainingLabelExportReader>());
        services.TryAddScoped<RoadGuardSystem.Services.Integration.ICaseDefectReadReader, RoadGuardSystem.Services.Implementations.Integration.CaseDefectReadReader>();
        services.TryAddScoped<RoadGuardSystem.Services.Reporting.IReportingService, RoadGuardSystem.Services.Reporting.ReportingService>();
        services.TryAddScoped<RoadGuardSystem.Services.Reporting.ICurrentRepairFactsReader, RoadGuardSystem.Services.Reporting.CurrentRepairFactsReader>();
        services.TryAddScoped<RoadGuardSystem.Services.Retention.IRetentionService, RoadGuardSystem.Services.Retention.RetentionService>();
        services.TryAddScoped<RoadGuardSystem.Services.Exports.IExportRenderer, RoadGuardSystem.Services.Exports.ExportRenderer>();
        services.TryAddScoped<RoadGuardSystem.Services.Exports.IExportService, RoadGuardSystem.Services.Exports.ExportService>();
        services.TryAddSingleton<RoadGuardSystem.Services.Processing.Anh02.SyntheticAiFixture>();
        services.TryAddScoped<RoadGuardSystem.Services.Processing.Anh02.Anh02AiService>();
        services.TryAddScoped<RoadGuardSystem.Services.Processing.Anh02.IAnh02AiService>(provider => provider.GetRequiredService<RoadGuardSystem.Services.Processing.Anh02.Anh02AiService>());
        services.TryAddScoped<RoadGuardSystem.Services.Integration.IAiCandidateFactsReader>(provider => provider.GetRequiredService<RoadGuardSystem.Services.Processing.Anh02.Anh02AiService>());
        services.TryAddScoped<RoadGuardSystem.Services.Integration.IMatchingCandidateSnapshotReader,
            RoadGuardSystem.Services.Implementations.Defects.MatchingCandidateSnapshotReader>();
        return services;
    }
}
