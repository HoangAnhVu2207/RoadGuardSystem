using Asp.Versioning;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RoadGuardSystem.API.Constants;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.BackgroundServices;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.Services.Authentication;
using RoadGuardSystem.Services.Extensions;
using RoadGuardSystem.Services.Options;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Projects;
using RoadGuardSystem.Services.Warranties;
using RoadGuardSystem.Services.Surveys;
using RoadGuardSystem.Services.Inspections;
using RoadGuardSystem.Services.Implementations.Inspections;
using RoadGuardSystem.Services.Processing;
using RoadGuardSystem.Services.Implementations.Processing;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Services.Implementations.Files;
using RoadGuardSystem.Services.Messaging;
using RoadGuardSystem.Services.Integration;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RoadGuardSystem.API.Extensions;

/// <summary>
/// Service collection extension methods for registering API platform foundation services.
/// Keeps Program.cs clean and modular.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddApiPlatformServices(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isProduction)
    {
        services.AddRoadGuardAuthenticationApplication(configuration, isProduction);

        var jwtOptions = new JwtOptions();
        configuration.GetRequiredSection(JwtOptions.SectionName).Bind(jwtOptions);
        var jwtValidation = new JwtOptionsValidator().Validate(JwtOptions.SectionName, jwtOptions);
        if (jwtValidation.Failed)
        {
            throw new OptionsValidationException(
                JwtOptions.SectionName,
                typeof(JwtOptions),
                jwtValidation.Failures!);
        }

        var aiOptions = new AiServiceTokenOptions();
        configuration.GetSection(AiServiceTokenOptions.Section).Bind(aiOptions);
        services.AddSingleton(aiOptions);
        services.AddSingleton<AiCallbackTokens>();
        services.AddScoped<AiDispatchAdapter>();
        services.AddAuthentication(options =>
            {
                options.DefaultScheme = WebCookieConfiguration.UserScheme;
                options.DefaultChallengeScheme = WebCookieConfiguration.UserScheme;
            })
            .AddPolicyScheme(WebCookieConfiguration.UserScheme, null,
                options => options.ForwardDefaultSelector = WebCookieConfiguration.SelectScheme)
            .AddJwtBearer(options => JwtBearerConfiguration.Configure(options, jwtOptions))
            .AddJwtBearer(AiServiceJwtBearerConfiguration.Scheme, _ => { })
            .AddCookie(WebCookieConfiguration.Scheme, WebCookieConfiguration.Configure);
        services.AddOptions<JwtBearerOptions>(AiServiceJwtBearerConfiguration.Scheme)
            .Configure<AiCallbackTokens>((options, tokens) => AiServiceJwtBearerConfiguration.Configure(options, tokens));
        services.AddOptions<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(WebCookieConfiguration.Scheme)
            .Configure<TimeProvider>((options, clock) => options.TimeProvider = clock);
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "__Host-RoadGuardCsrf";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
        });
        services.AddScoped<RoadGuardSystem.Services.Reporting.IDefectStatisticsService, RoadGuardSystem.Services.Reporting.DefectStatisticsService>();
        services.AddScoped<WebCookieActivityFilter>();
        services.AddAuthorization(options =>
        {
            options.AddPolicy(ProjectAuthorizationPolicies.WorkPackageRead, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new ProjectAccessRequirement());
            });
            options.AddPolicy("AiCallback", policy =>
            {
                HandoffPolicyGates.ConfigureAiCallback(policy, configuration);
            });
        });
        services.AddScoped<IProjectScopeGuard, ProjectScopeGuard>();
        services.AddScoped<IProjectWorkPackageService, ProjectWorkPackageService>();
        services.AddScoped<IProjectListService, ProjectListService>();
        services.AddScoped<RoadGuardSystem.Services.Staff.IStaffReadService, RoadGuardSystem.Services.Staff.StaffReadService>();
        services.AddScoped<RoadGuardSystem.Services.Identity.IStaffPhoneNumberService, RoadGuardSystem.Services.Identity.StaffPhoneNumberService>();
        services.AddScoped<IProjectCreationService, ProjectCreationService>();
        services.AddScoped<IProjectUpdateService, ProjectUpdateService>();
        services.AddScoped<IPrimaryProjectManagerService, PrimaryProjectManagerService>();
        services.AddScoped<IWarrantyCreationService, WarrantyCreationService>();
        services.AddScoped<IRoadSectionVersionService, RoadSectionVersionService>();
        services.AddScoped<IGeometryWorkflowService, GeometryWorkflowService>();
        services.AddScoped<RoadGuardSystem.Services.Collections.CollectionReadService>();
        services.AddScoped<RoadGuardSystem.Repositories.Collections.ICollectionReadRepository, RoadGuardSystem.Repositories.Implementations.Collections.CollectionReadRepository>();
        services.AddScoped<IPavementWorkflowService, PavementWorkflowService>();
        services.AddScoped<ISurveyAssignmentService, SurveyAssignmentService>();
        services.AddScoped<ISurveyPlanningService, SurveyPlanningService>();
        services.AddScoped<IInspectionTaskQueryService, InspectionTaskQueryService>();
        services.AddScoped<IFieldInspectionWorkflowService, FieldInspectionWorkflowService>();
        services.AddScoped<IFieldDiscoveryService, FieldDiscoveryService>();
        services.AddScoped<IFieldRepairPointService, FieldRepairPointService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.INormalDispatchService, RoadGuardSystem.Services.Implementations.Repairs.NormalDispatchService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairLateClaimService, RoadGuardSystem.Services.Repairs.RepairLateClaimService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairWorkflowService, RoadGuardSystem.Services.Implementations.Repairs.RepairWorkflowService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.RepairSourceEvidenceService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairProducerService, RoadGuardSystem.Services.Implementations.Repairs.RepairProducerService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.INotificationSupervisorService, RoadGuardSystem.Services.Implementations.Repairs.NotificationSupervisorService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairExecutionService, RoadGuardSystem.Services.Implementations.Repairs.RepairExecutionService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairPolicyService, RoadGuardSystem.Services.Implementations.Repairs.RepairPolicyService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairEligibilityService, RoadGuardSystem.Services.Implementations.Repairs.RepairEligibilityService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRoadCoverageService, RoadGuardSystem.Services.Implementations.Repairs.RoadCoverageService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairLifecycleService, RoadGuardSystem.Services.Implementations.Repairs.RepairLifecycleService>();
        services.AddScoped<RoadGuardSystem.Services.Repairs.IRepairSafetyService, RoadGuardSystem.Services.Implementations.Repairs.RepairSafetyService>();
        services.AddScoped<RoadGuardSystem.Services.Offline.IOfflineWorkflowService, RoadGuardSystem.Services.Offline.OfflineWorkflowService>();
        services.AddScoped<RoadGuardSystem.Services.Projects.IProjectLifecycleService, RoadGuardSystem.Services.Projects.ProjectLifecycleService>();
        services.AddScoped<ISurveyV2Service, SurveyV2Service>();
        services.AddScoped<ISurveyAssessmentService, SurveyAssessmentService>();
        services.AddScoped<IProcessingV2Service, ProcessingV2Service>();
        services.AddScoped<IUploadService, UploadService>();
        services.AddSingleton<RoadGuardSystem.Repositories.Files.IUploadVerificationSignal, UploadVerificationSignal>();
        services.AddScoped<IReporterEvidenceService, ReporterEvidenceService>();
        services.AddHuy01ReporterServices();
        services.AddOptions<RoadGuardSystem.Services.Options.ReportPossibleMatchesOptions>()
            .BindConfiguration("ReportPossibleMatches").ValidateDataAnnotations().ValidateOnStart();
        services.Configure<RoadGuardSystem.Services.Exports.ExportOptions>(configuration.GetSection("Anh02:Export"));
        services.Configure<RoadGuardSystem.Services.Processing.Anh02.Anh02AiOptions>(configuration.GetSection("Anh02"));
        services.AddScoped<IAnhHuyProducerService, AnhHuyProducerService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddHostedService<ValidationRunWorker>();
        services.AddScoped<RoadGuardSystem.Services.Messaging.H6NotificationDispatchService>();
        services.AddScoped<RoadGuardSystem.Services.Messaging.H6NotificationReadService>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IBusinessDutyRepository, RoadGuardSystem.Repositories.Messaging.BusinessDutyRepository>();
        services.AddScoped<RoadGuardSystem.Services.Messaging.BusinessDutyService>();
        services.AddScoped<RoadGuardSystem.Repositories.Messaging.IClockDutyRepository, RoadGuardSystem.Repositories.Messaging.ClockDutyRepository>();
        services.AddScoped<RoadGuardSystem.Services.Messaging.ClockDutyService>();
        services.AddHostedService<RoadGuardSystem.API.Workers.H6NotificationWorker>();
        services.AddScoped<IAuthorizationHandler, ProjectAccessAuthorizationHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProjectAuthorizationMiddlewareResultHandler>();

        // 1. Health Checks (unversioned process liveness check, no DB or Docker required)
        services.AddHealthChecks();

        // 2. ProblemDetails RFC 7807/9110 configuration
        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                var httpContext = context.HttpContext;
                var correlationId = httpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey] as string
                    ?? httpContext.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeaderName].ToString();

                if (string.IsNullOrWhiteSpace(correlationId) || !Guid.TryParse(correlationId, out _))
                {
                    correlationId = Guid.NewGuid().ToString();
                    httpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey] = correlationId;
                    httpContext.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeaderName] = correlationId;
                }

                context.ProblemDetails.Extensions["correlationId"] = correlationId;
                context.ProblemDetails.Instance ??= httpContext.Request.Path;

                // Enforce generic message and code on internal server errors (500)
                if (context.ProblemDetails.Status is null or >= StatusCodes.Status500InternalServerError)
                {
                    context.ProblemDetails.Status = StatusCodes.Status500InternalServerError;
                    context.ProblemDetails.Title = "Internal Server Error";
                    context.ProblemDetails.Detail = "An unexpected internal server error occurred.";
                    context.ProblemDetails.Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1";
                    context.ProblemDetails.Extensions["code"] = ApiErrorCodes.InternalError;
                }
                else if (context.ProblemDetails.Status == StatusCodes.Status404NotFound)
                {
                    context.ProblemDetails.Title ??= "Not Found";
                    context.ProblemDetails.Detail ??= "The requested resource was not found.";
                    context.ProblemDetails.Type = "https://tools.ietf.org/html/rfc9110#section-15.5.5";
                    context.ProblemDetails.Extensions["code"] = ApiErrorCodes.NotFound;
                }
                else if (context.ProblemDetails.Status == StatusCodes.Status400BadRequest)
                {
                    context.ProblemDetails.Title ??= "Bad Request";
                    context.ProblemDetails.Type ??= "https://tools.ietf.org/html/rfc9110#section-15.5.1";
                    if (!context.ProblemDetails.Extensions.ContainsKey("code"))
                    {
                        context.ProblemDetails.Extensions["code"] = ApiErrorCodes.ValidationError;
                    }
                }
                else if (context.ProblemDetails.Status == StatusCodes.Status405MethodNotAllowed)
                {
                    context.ProblemDetails.Title ??= "Method Not Allowed";
                    context.ProblemDetails.Type ??= "https://tools.ietf.org/html/rfc9110#section-15.5.6";
                    context.ProblemDetails.Extensions["code"] = ApiErrorCodes.MethodNotAllowed;
                }
                else if (context.ProblemDetails.Status == StatusCodes.Status415UnsupportedMediaType)
                {
                    context.ProblemDetails.Title ??= "Unsupported Media Type";
                    context.ProblemDetails.Type ??= "https://tools.ietf.org/html/rfc9110#section-15.5.16";
                    context.ProblemDetails.Extensions["code"] = ApiErrorCodes.UnsupportedMediaType;
                }

                // Security invariant: Purge any stack trace, internal exception type, or machine path
                context.ProblemDetails.Extensions.Remove("exception");
                context.ProblemDetails.Extensions.Remove("stackTrace");
                context.ProblemDetails.Extensions.Remove("trace");

                if (context.ProblemDetails.Detail != null &&
                    (context.ProblemDetails.Detail.Contains(":\\", StringComparison.Ordinal) ||
                     context.ProblemDetails.Detail.Contains("System.Text.Json", StringComparison.OrdinalIgnoreCase) ||
                     context.ProblemDetails.Detail.Contains("Exception", StringComparison.OrdinalIgnoreCase)))
                {
                    context.ProblemDetails.Detail = "An error occurred while processing the request.";
                }
            };
        });

        // 3. API Model Validation configuration
        services.Configure<ApiBehaviorOptions>(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                var httpContext = context.HttpContext;
                var correlationId = httpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey] as string
                    ?? httpContext.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeaderName].ToString();

                if (string.IsNullOrWhiteSpace(correlationId) || !Guid.TryParse(correlationId, out _))
                {
                    correlationId = Guid.NewGuid().ToString();
                    httpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey] = correlationId;
                    httpContext.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeaderName] = correlationId;
                }

                var problemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "One or more validation errors occurred.",
                    Detail = "The request payload failed validation.",
                    Instance = httpContext.Request.Path,
                    Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1"
                };

                problemDetails.Extensions["code"] = ApiErrorCodes.ValidationError;
                problemDetails.Extensions["correlationId"] = correlationId;

                var errors = new Dictionary<string, string[]>();
                foreach (var (key, value) in context.ModelState)
                {
                    if (value.Errors.Count > 0)
                    {
                        var sanitized = value.Errors
                            .Select(e => SanitizeValidationErrorMessage(e.ErrorMessage, e.Exception))
                            .ToArray();
                        errors[key] = sanitized;
                    }
                }
                problemDetails.Extensions["errors"] = errors;

                return new BadRequestObjectResult(problemDetails)
                {
                    ContentTypes = { "application/problem+json" }
                };
            };
        });

        // 4. API Versioning
        services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
            options.ReportApiVersions = true;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        })
        .AddMvc()
        .AddApiExplorer(options =>
        {
            options.GroupNameFormat = "'v'VVV";
            options.SubstituteApiVersionInUrl = true;
        });

        // 5. OpenAPI / Swagger documentation
        services.AddTransient<IConfigureOptions<SwaggerGenOptions>, ConfigureSwaggerOptions>();
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();

        return services;
    }

    private static string SanitizeValidationErrorMessage(string errorMessage, Exception? exception)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return "Invalid field value or format.";
        }

        if (errorMessage.Contains("System.Text.Json", StringComparison.OrdinalIgnoreCase) ||
            errorMessage.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
            errorMessage.Contains(":\\", StringComparison.Ordinal))
        {
            return "Malformed JSON syntax or invalid value format.";
        }

        return errorMessage;
    }
}
