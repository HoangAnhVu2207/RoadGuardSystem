using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RoadGuardSystem.API.Extensions;

/// <summary>
/// Configures SwaggerGenOptions dynamically using IApiVersionDescriptionProvider.
/// Ensures v1 OpenAPI document is always configured and accurately describes versioned routes.
/// </summary>
public class ConfigureSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    private readonly IApiVersionDescriptionProvider _provider;

    public ConfigureSwaggerOptions(IApiVersionDescriptionProvider provider)
    {
        _provider = provider;
    }

    public void Configure(SwaggerGenOptions options)
    {
        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "RoadGuard JWT access token."
        });
        options.OperationFilter<AuthorizeOperationFilter>();
        options.OperationFilter<OfflineTimeAnchorOperationFilter>();
        options.OperationFilter<RepairLateClaimOperationFilter>();
        options.SchemaFilter<RepairLateClaimOperationFilter>();
        options.OperationFilter<ManualContractOperationFilter>();
        options.OperationFilter<DiscoveryCollectionOperationFilter>();
        options.OperationFilter<NotificationSupervisorOperationFilter>();
        options.OperationFilter<StaffPhoneNumberOperationFilter>();
        options.OperationFilter<CaseReportDetailsOperationFilter>();
        options.OperationFilter<ProjectCreationWebOperationFilter>();
        options.OperationFilter<EligibleSurveyDroneOperationFilter>();
        options.OperationFilter<DroneRegistryOperationFilter>();
        options.OperationFilter<DefectGroupOperationFilter>();
        options.SchemaFilter<DefectGroupOperationFilter>();
        options.OperationFilter<SurveyPlanCompletionOperationFilter>();
        options.OperationFilter<SurveyOccurrenceOperationFilter>();
        options.OperationFilter<UploadCancelOperationFilter>();
        options.OperationFilter<GeometrySubmissionOperationFilter>();
        options.OperationFilter<WebPmCompletionOperationFilter>();
        options.OperationFilter<FieldSafetyAiOperationFilter>();
        options.OperationFilter<WebBReadOperationFilter>();
        options.OperationFilter<ReporterRoutingOperationFilter>();
        options.SchemaFilter<ReporterRoutingOperationFilter>();
        options.SchemaFilter<FieldSafetyAiOperationFilter>();
        options.SchemaFilter<WebBReadOperationFilter>();
        options.SchemaFilter<ManualContractSchemaFilter>();
        options.OperationFilter<EvidencePreviewOperationFilter>();
        options.SchemaFilter<DroneRegistryOperationFilter>();
        options.AddSecurityDefinition("AiServiceBearer", new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", Description = "Dedicated RS256 AI callback JWT: issuer roadguard-backend, audience roadguard-ai-callback, separate kid/keyring, TTL 300 seconds, jobId/attemptId binding. Human JWTs are rejected." });
        AddCookie(options, "WebSession", "__Host-RoadGuardSession", "Browser-managed Secure HttpOnly session cookie, obtained by web login. Swagger Authorize cannot set HttpOnly cookies.");
        AddCookie(options, "WebRenewal", "__Host-RoadGuardRenewal", "Browser-managed protected renewal cookie, obtained by web login; do not copy or expose it.");
        AddCookie(options, "AntiforgeryCookie", "__Host-RoadGuardCsrf", "Browser-managed antiforgery cookie from GET /api/v1/auth/web/csrf; paired with X-CSRF-TOKEN.");
        options.AddSecurityDefinition("CsrfToken", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-CSRF-TOKEN", Description = "Copy the actual requestToken from GET /api/v1/auth/web/csrf in the same browser. Required for cookie-authenticated unsafe requests." });

        var descriptions = _provider.ApiVersionDescriptions;
        if (descriptions.Count == 0)
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "RoadGuard API v1",
                Version = "v1",
                Description = "RoadGuard System API platform."
            });
        }
        else
        {
            var hasV1 = false;
            foreach (var description in descriptions)
            {
                if (description.GroupName.Equals("v1", StringComparison.OrdinalIgnoreCase))
                {
                    hasV1 = true;
                }
                options.SwaggerDoc(description.GroupName, CreateInfoForApiVersion(description));
            }

            if (!hasV1)
            {
                options.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "RoadGuard API v1",
                    Version = "v1",
                    Description = "RoadGuard System API platform."
                });
            }
        }
    }

    private static void AddCookie(SwaggerGenOptions options, string id, string name, string description) =>
        options.AddSecurityDefinition(id, new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Cookie, Name = name, Description = description });

    private static OpenApiInfo CreateInfoForApiVersion(ApiVersionDescription description)
    {
        var info = new OpenApiInfo
        {
            Title = $"RoadGuard API {description.GroupName}",
            Version = description.ApiVersion.ToString(),
            Description = "RoadGuard System API platform."
        };

        if (description.IsDeprecated)
        {
            info.Description += " (This API version has been deprecated).";
        }

        return info;
    }
}
