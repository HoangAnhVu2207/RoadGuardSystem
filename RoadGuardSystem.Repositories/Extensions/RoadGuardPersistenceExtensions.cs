using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.Repositories.Options;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Seeding;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Identity;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Transactions;
using RoadGuardSystem.Repositories.Warranties;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Repositories.Surveys;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Surveys;
using RoadGuardSystem.Repositories.Implementations.Files;
using RoadGuardSystem.Repositories.Interfaces.Surveys;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.Repositories.Implementations.Processing;

namespace RoadGuardSystem.Repositories.Extensions;

/// <summary>
/// Service collection extension methods for registering RoadGuard persistence and SQL Server + NetTopologySuite DbContext.
/// </summary>
public static class RoadGuardPersistenceExtensions
{
    /// <summary>
    /// Registers RoadGuard database options with fail-fast validation and configures RoadGuardDbContext with SQL Server and NetTopologySuite.
    /// Production security mode is passed explicitly from the host environment, preventing configuration tampering.
    /// Missing or malformed configuration fails immediately on registration.
    /// </summary>
    public static IServiceCollection AddRoadGuardPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isProduction = true,
        Action<RoadGuardDatabaseOptions>? configure = null)
    {
        var options = new RoadGuardDatabaseOptions();
        var section = configuration.GetSection(RoadGuardDatabaseOptions.SectionName);
        if (section.Exists())
        {
            section.Bind(options);
        }

        configure?.Invoke(options);

        // Fail-fast: validate immediately during registration with isProduction from host environment
        RoadGuardDatabaseOptionsValidator.ValidateOrThrow(options, isProduction);

        services.Configure<RoadGuardDatabaseOptions>(opt =>
        {
            if (section.Exists())
            {
                section.Bind(opt);
            }
            configure?.Invoke(opt);
        });

        services.AddSingleton<IValidateOptions<RoadGuardDatabaseOptions>>(
            new RoadGuardDatabaseOptionsValidator(isProduction));

        services.Configure<SessionDeviceMetadataOptions>(opt =>
        {
            var metadataSection = configuration.GetSection(SessionDeviceMetadataOptions.SectionName);
            if (metadataSection.Exists())
            {
                metadataSection.Bind(opt);
            }
        });

        services.Configure<FileStorageOptions>(opt =>
        {
            var fileStorageSection = configuration.GetSection(FileStorageOptions.SectionName);
            if (fileStorageSection.Exists())
            {
                fileStorageSection.Bind(opt);
            }
        });

        services.Configure<MinioStorageOptions>(opt =>
        {
            var minioSection = configuration.GetSection(MinioStorageOptions.SectionName);
            if (minioSection.Exists())
            {
                minioSection.Bind(opt);
            }
        });

        services.Configure<UploadSessionOptions>(opt =>
        {
            var uploadSessionSection = configuration.GetSection(UploadSessionOptions.SectionName);
            if (uploadSessionSection.Exists())
            {
                uploadSessionSection.Bind(opt);
            }
        });
        services.AddOptions<UploadSessionOptions>()
            .Validate(options => options.PrivateEvidenceSignedUrlLifetimeSeconds == 300,
                "Private evidence signed URL lifetime must be exactly 300 seconds.")
            .ValidateOnStart();

        services.AddScoped<RoadGuardSystem.Repositories.Reporting.IDefectStatisticsRepository, RoadGuardSystem.Repositories.Implementations.Reporting.DefectStatisticsRepository>();
        services.AddScoped<RoadGuardTransactionService>();
        services.AddScoped<IdempotencyOperationService>();
        services.AddScoped<ConsumerEffectService>();
        services.AddScoped<NotificationOutboxConsumer>();
        services.AddScoped<IOutboxWorkRepository, OutboxWorkRepository>();
        services.AddScoped<IProjectMembershipRepository, ProjectMembershipReadModel>();
        services.AddScoped<IProjectWorkPackageRepository, ProjectWorkPackageReadModel>();
        services.AddScoped<IProjectListRepository, ProjectListReadModel>();
        services.AddScoped<RoadGuardSystem.Repositories.Staff.IStaffReadRepository, RoadGuardSystem.Repositories.Staff.StaffReadRepository>();
        services.AddScoped<IProjectCreationRepository, ProjectCreationPersistenceService>();
        services.AddScoped<IProjectUpdateRepository, ProjectUpdatePersistenceService>();
        services.AddScoped<IPrimaryProjectManagerRepository, PrimaryProjectManagerPersistenceService>();
        services.AddScoped<IRoadSectionVersionRepository, RoadSectionVersionPersistenceService>();
        services.AddScoped<IGeometryWorkflowRepository, GeometryWorkflowPersistenceService>();
        services.AddScoped<IPavementWorkflowRepository, PavementWorkflowRepository>();
        services.AddScoped<IWarrantyRepository, WarrantyPersistenceService>();
        services.AddScoped<ISurveyAssignmentRepository, SurveyAssignmentPersistenceService>();
        services.AddScoped<ISurveyDataValidationAdmissionRepository, SurveyDataValidationAdmissionPersistenceService>();
        services.AddScoped<ISurveyPlanningRepository, SurveyPlanningPersistenceService>();
        services.AddScoped<IInspectionTaskReadRepository, InspectionTaskReadRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Implementations.Offline.OfflineAdmissionValidator>();
        services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflineFieldAdmissionValidator>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Offline.OfflineAdmissionValidator>());
        services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflineEvidenceAdmissionValidator>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Offline.OfflineAdmissionValidator>());
        services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflineUploadAdmissionValidator>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Offline.OfflineAdmissionValidator>());
        services.AddScoped<IFieldInspectionWorkflowRepository, FieldInspectionWorkflowRepository>();
        services.AddScoped<IDefectGroupRepository, DefectGroupRepository>();
        services.AddScoped<FieldDiscoveryRepository>();
        services.AddScoped<IFieldDiscoveryRepository>(provider => provider.GetRequiredService<FieldDiscoveryRepository>());
        services.AddScoped<IFieldCandidateSourceReader>(provider => provider.GetRequiredService<FieldDiscoveryRepository>());
        services.AddScoped<IFieldRepairPointRepository>(provider => provider.GetRequiredService<FieldDiscoveryRepository>());
        services.AddScoped<IFieldPolicyPointRepository>(provider => provider.GetRequiredService<FieldDiscoveryRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflinePointCommandAdapter>(provider => provider.GetRequiredService<FieldDiscoveryRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflinePointAdmissionValidator>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Offline.OfflineAdmissionValidator>());
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.INormalDispatchRepository, RoadGuardSystem.Repositories.Implementations.Repairs.NormalDispatchRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairLateClaimRepository, RoadGuardSystem.Repositories.Implementations.Repairs.RepairLateClaimRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.INotificationSupervisorRepository, RoadGuardSystem.Repositories.Implementations.Repairs.NotificationSupervisorRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairWorkflowRepository>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairSourceEvidenceRepository>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairProducerRepository>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairAssignmentTransactionAdapter>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairExecutionRepository>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflineRepairCommandAdapter>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairPolicyRepository, RoadGuardSystem.Repositories.Implementations.Repairs.RepairPolicyRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairEligibilityRepository, RoadGuardSystem.Repositories.Implementations.Repairs.RepairEligibilityRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRoadCoverageRepository, RoadGuardSystem.Repositories.Implementations.Repairs.RoadCoverageRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairLifecycleRepository>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Repairs.IRepairSafetyRepository, RoadGuardSystem.Repositories.Implementations.Repairs.RepairSafetyRepository>();
        services.TryAddScoped<RoadGuardSystem.Repositories.Reporting.ICurrentRepairFactsRepository, RoadGuardSystem.Repositories.Implementations.Reporting.CurrentRepairFactsRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Projects.IProjectLifecycleRepository, RoadGuardSystem.Repositories.Projects.ProjectLifecycleRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Offline.IOfflineWorkflowRepository, RoadGuardSystem.Repositories.Implementations.Offline.OfflineWorkflowRepository>();
        services.AddScoped<ISurveyV2Repository, SurveyV2PersistenceService>();
        services.AddScoped<ISurveyAssessmentRepository, SurveyAssessmentRepository>();
        services.AddScoped<IProcessingV2Repository, ProcessingV2PersistenceService>();
        services.AddScoped<IAiDispatchSource, AiDispatchSourceRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.H6ProtectedNotificationRepository>();
        services.AddScoped<INotificationRepository>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Messaging.H6ProtectedNotificationRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationOperationsRepository>(provider => provider.GetRequiredService<RoadGuardSystem.Repositories.Messaging.H6ProtectedNotificationRepository>());
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationSourceAdapter, RoadGuardSystem.Repositories.Messaging.H6SurveyNotificationSourceAdapter>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationSourceAdapter, RoadGuardSystem.Repositories.Messaging.H6FieldNotificationSourceAdapter>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationSourceAdapter, RoadGuardSystem.Repositories.Messaging.H6RepairNotificationSourceAdapter>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationSourceAdapter, RoadGuardSystem.Repositories.Messaging.H6DeadlineNotificationSourceAdapter>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationSourceAdapter, RoadGuardSystem.Repositories.Messaging.H6WeeklyReviewSourceAdapter>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationSourceAdapter, RoadGuardSystem.Repositories.Messaging.H6SafetyNotificationSourceAdapter>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationDispatchRepository, RoadGuardSystem.Repositories.Messaging.H6NotificationDispatchRepository>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IH6NotificationUnknownAuditRepository, RoadGuardSystem.Repositories.Messaging.H6NotificationUnknownAuditRepository>();
        services.AddScoped<IIdentityRepository, IdentityRepository>();
        services.AddScoped<IIdentityV2Repository, IdentityRepository>();
        services.AddScoped<IReporterPasswordResetRepository, RoadGuardSystem.Repositories.Implementations.Identity.ReporterPasswordResetRepository>();
        services.AddScoped<IIdentityOnboardingRepository, IdentityOnboardingRepository>();
        services.AddSingleton<IFileContentStore>(provider =>
            new LocalFileContentStore(provider.GetRequiredService<IOptions<FileStorageOptions>>().Value));
        services.AddScoped<IFileRepository, FileRepository>();
        services.AddSingleton<IUploadObjectStorage, MinioUploadObjectStorage>();
        services.AddScoped<IUploadRepository, UploadPersistenceService>();
        services.AddScoped<IReporterEvidenceRepository, ReporterEvidencePersistenceService>();
        services.AddHuy01ReporterPersistence();
        services.AddScoped<IAnhHuyFactsRepository, AnhHuyFactsRepository>();
        services.AddScoped<Microsoft.AspNetCore.Identity.IUserStore<RoadGuardSystem.BusinessObjects.Identity.ApplicationUser>, RoadGuardUserStore>();
        services.AddScoped<Microsoft.AspNetCore.Identity.IRoleStore<RoadGuardSystem.BusinessObjects.Identity.ApplicationRole>, RoadGuardRoleStore>();

        services.AddDbContext<RoadGuardDbContext>((sp, dbContextOptions) =>
        {
            var dbOpts = sp.GetRequiredService<IOptions<RoadGuardDatabaseOptions>>().Value;
            dbContextOptions.UseSqlServer(dbOpts.ConnectionString, sqlOptions =>
            {
                sqlOptions.UseNetTopologySuite();
                sqlOptions.CommandTimeout(dbOpts.CommandTimeoutSeconds);
                if (dbOpts.MaxRetryCount > 0)
                {
                    sqlOptions.EnableRetryOnFailure(dbOpts.MaxRetryCount);
                }
            });

            if (dbOpts.EnableDetailedErrors)
            {
                dbContextOptions.EnableDetailedErrors();
            }

            if (dbOpts.EnableSensitiveDataLogging)
            {
                dbContextOptions.EnableSensitiveDataLogging();
            }
        });

        return services;
    }

    /// <summary>
    /// Registers the database seeder framework and any registered seed steps.
    /// </summary>
    public static IServiceCollection AddRoadGuardSeeding(
        this IServiceCollection services,
        bool includeDevelopmentUsers = false)
    {
        services.AddScoped<IDatabaseSeeder, DatabaseSeeder>();
        services.AddScoped<ISeedStep, IdentityRoleSeedStep>();
        services.AddScoped<ISeedStep, DroneDeviceSeedStep>();
        if (includeDevelopmentUsers)
        {
            services.AddScoped<ISeedStep, PostmanUserSeedStep>();
            services.AddScoped<ISeedStep, PostmanScenarioSeedStep>();
        }

        return services;
    }
}
