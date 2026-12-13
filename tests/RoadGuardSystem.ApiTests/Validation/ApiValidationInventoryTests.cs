using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RoadGuardSystem.API.Extensions;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.Repositories;
using Xunit;
using Xunit.Abstractions;

namespace RoadGuardSystem.ApiTests.Validation;

/// <summary>
/// Routing/binding metadata evidence only. This does not execute controller validation,
/// domain guards, authenticated authorization, persistence, or recovery workflows.
/// </summary>
public sealed class ApiValidationInventoryTests(ITestOutputHelper output)
{
    private const string ProductionProfile = "Production-isolated-platform-test-host";
    private const string ReadinessProfile = "Development-handoff-route-mapping-only";
    private static readonly Assembly ProductionAssembly = typeof(Program).Assembly;
    private static readonly JsonSerializerOptions InventoryJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public async Task RuntimeInventoryReconcilesProductionActionsAndRecordsConditionalReadiness()
    {
        // Pin startup controls before Program runs. Never initialize a real handoff,
        // wait for server dependencies, migrate/seed, or start background workers.
        await using var factory = new CustomWebApplicationFactory().WithWebHostBuilder(builder =>
        {
            foreach (var key in DisabledStartupControls)
                builder.UseSetting(key, "false");
            builder.UseSetting("ServerDeployment:Maintenance", "");
        });
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var services = factory.Services;
        var configuration = services.GetRequiredService<IConfiguration>();
        Assert.Equal(Environments.Production, services.GetRequiredService<IHostEnvironment>().EnvironmentName);
        foreach (var key in DisabledStartupControls)
            Assert.False(configuration.GetValue<bool>(key), key + " must stay disabled in this inventory host.");

        var allActions = services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
        var actions = allActions.Where(IsProductionAction).ToArray();
        var endpoints = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        var controllerEndpoints = endpoints.Where(endpoint =>
            endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action && IsProductionAction(action)).ToArray();
        Assert.NotEmpty(actions);
        Assert.NotEmpty(controllerEndpoints);
        // Confirm that filtering is exercised: this factory deliberately registers ApiTests probes.
        Assert.Contains(allActions, action => action.ControllerTypeInfo.Assembly == typeof(ApiValidationInventoryTests).Assembly);

        Assert.Equal(actions.Select(action => action.Id).OrderBy(id => id, StringComparer.Ordinal),
            controllerEndpoints.Select(endpoint => endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>().Id)
                .Distinct().OrderBy(id => id, StringComparer.Ordinal));
        foreach (var action in actions)
        {
            Assert.All(action.Parameters, parameter => Assert.IsAssignableFrom<ControllerParameterDescriptor>(parameter));
            var matched = controllerEndpoints.Where(endpoint =>
                endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>().Id == action.Id).ToArray();
            Assert.NotEmpty(matched);
            Assert.All(matched, endpoint => Assert.Equal(NormalizeRoute(action.AttributeRouteInfo?.Template),
                NormalizeRoute(endpoint.RoutePattern.RawText)));
            var declaredMethods = action.ActionConstraints?.OfType<HttpMethodActionConstraint>()
                .SelectMany(constraint => constraint.HttpMethods).Distinct().OrderBy(method => method, StringComparer.Ordinal).ToArray() ?? [];
            if (declaredMethods.Length != 0)
                Assert.Equal(declaredMethods, matched.SelectMany(Methods).Distinct().OrderBy(method => method, StringComparer.Ordinal));
        }

        var modelProvider = Assert.IsAssignableFrom<ModelMetadataProvider>(services.GetRequiredService<IModelMetadataProvider>());
        var jsonOptions = services.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        var fallbackAuthorization = services.GetRequiredService<IOptions<AuthorizationOptions>>().Value.FallbackPolicy is not null;
        var schemas = new Dictionary<string, DtoSchema>(StringComparer.Ordinal);
        var operations = new List<Operation>();
        foreach (var endpoint in endpoints)
        {
            var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (action is not null && !IsProductionAction(action)) continue;
            operations.AddRange(DescribeEndpoint(endpoint, action, ProductionProfile, fallbackAuthorization, modelProvider, jsonOptions, schemas));
        }

        Assert.Contains(operations, operation => operation.RouteTemplate == "/health" && operation.Kind == "minimal");
        Assert.DoesNotContain(operations, operation => operation.RouteTemplate == "/ready");

        // /ready is conditional on Handoff:Enabled. Calling Program with that flag
        // would bootstrap SQL/storage. Map the actual production delegate on a separate,
        // unstarted builder instead; its service factories refuse dependency resolution.
        var readinessBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        readinessBuilder.Configuration["Handoff:Enabled"] = "true";
        readinessBuilder.Services.AddScoped<RoadGuardDbContext>(_ =>
            throw new InvalidOperationException("Readiness inventory must not resolve or call SQL."));
        await using var readinessApp = readinessBuilder.Build();
        HandoffBootstrap.MapReadiness(readinessApp);
        var readinessEndpoints = ((IEndpointRouteBuilder)readinessApp).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        var readinessEndpoint = Assert.Single(readinessEndpoints);
        Assert.Equal("/ready", NormalizeRoute(readinessEndpoint.RoutePattern.RawText));
        Assert.Collection(Methods(readinessEndpoint), method => Assert.Equal("GET", method));
        operations.AddRange(DescribeEndpoint(readinessEndpoint, null, ReadinessProfile, false, modelProvider, jsonOptions, schemas));

        var ordered = operations.OrderBy(operation => operation.Profile, StringComparer.Ordinal)
            .ThenBy(operation => operation.RouteTemplate, StringComparer.Ordinal)
            .ThenBy(operation => operation.HttpMethod, StringComparer.Ordinal)
            .ThenBy(operation => operation.ApiVersion, StringComparer.Ordinal).ToArray();
        var duplicates = ordered.GroupBy(operation => (operation.Profile, operation.HttpMethod, operation.RouteTemplate, operation.ApiVersion))
            .Where(group => group.Count() > 1).Select(group => group.Key.ToString()).ToArray();
        Assert.True(duplicates.Length == 0, "Duplicate runtime operation identities: " + string.Join("; ", duplicates));
        Assert.All(ordered.Where(operation => operation.Kind == "mvc"), operation =>
        {
            Assert.Equal(ProductionAssembly.GetName().Name, operation.SourceAssembly);
            Assert.False(string.IsNullOrWhiteSpace(operation.Action));
            Assert.False(string.IsNullOrWhiteSpace(operation.ApiVersion));
        });
        Assert.Contains(schemas.Values, schema => schema.Properties.Any(property => property.ValidationAttributes.Length > 0));

        var inventory = new
        {
            evidence = "CURRENT_VERIFIED runtime routing and binding metadata; no domain-validation pass claim",
            productionAssembly = ProductionAssembly.GetName().Name,
            productionAssemblyModuleVersionId = ProductionAssembly.ManifestModule.ModuleVersionId,
            productionControllerActionDescriptors = actions.Length,
            excludedTestControllerActionDescriptors = allActions.Count(action => action.ControllerTypeInfo.Assembly == typeof(ApiValidationInventoryTests).Assembly),
            profiles = new[]
            {
                new { name = ProductionProfile, environment = Environments.Production, fullHostStarted = true,
                    controls = DisabledStartupControls.ToDictionary(key => key, _ => false),
                    note = "Disconnected factory SQL; no requests issued; hosted services removed; server/handoff/sandbox disabled." },
                new { name = ReadinessProfile, environment = Environments.Development, fullHostStarted = false,
                    controls = new Dictionary<string, bool> { ["Handoff:Enabled"] = true },
                    note = "Only HandoffBootstrap.MapReadiness executed on an unstarted builder. No handoff initialization or readiness request." }
            },
            limitations = new[]
            {
                "Inventory is not proof that every API validates input or meets its business contract.",
                "No authenticated/public controller request, database, storage, SMTP, worker, UI, APK, or deployment verification.",
                "Nullability and MVC IsRequired are metadata, not authority for a business-stage requirement; constructor attributes are recorded separately for records.",
                "Only explicitly mapped endpoint methods are counted. '*' means no IHttpMethodMetadata restriction (including health), not a synthetic GET.",
                "HEAD/OPTIONS are retained if present in EndpointDataSource; no automatic HEAD or CORS preflight operations are invented. CORS/middleware behavior needs separate HTTP tests.",
                "Development Swagger middleware and other middleware-only paths are not EndpointDataSource controller/minimal operations.",
                "Authorization describes endpoint metadata plus configured fallback only; action/service/project/resource/CSRF guards need separate evidence.",
                "Conditional readiness is mapping evidence only; server dependency health-check composition and other configuration profiles are not executed.",
                "DTO schemas capture public properties, validation annotations and MVC metadata. Custom binders/validators, serializer converters and domain guards are not executed."
            },
            operations = ordered,
            dtoSchemas = schemas.Values.OrderBy(schema => schema.Type, StringComparer.Ordinal).ToArray()
        };
        var serialized = JsonSerializer.Serialize(inventory, InventoryJsonOptions);
        WriteOptionalInventory(serialized);
        output.WriteLine($"Runtime metadata: {actions.Length} production action descriptors, {ordered.Count(operation => operation.Kind == "mvc")} MVC operations, " +
            $"{ordered.Count(operation => operation.Kind == "minimal")} minimal operations across the stated profiles, {schemas.Count} DTO schemas. No validation-completeness claim.");
    }

    private static readonly string[] DisabledStartupControls =
    [
        "Handoff:Enabled", "ServerDeployment:Enabled", "Sandbox:Enabled", "RoadGuardDatabase:InitializeOnStartup",
        "RoadGuardDatabase:SeedDevelopmentUsers", "Anh02:WorkersEnabled", "Anh02:MockEnabled", "AiRealWorker:Enabled",
        "VideoPreview:Enabled", "UploadSession:RecoveryEnabled"
    ];

    private static bool IsProductionAction(ControllerActionDescriptor action) => action.ControllerTypeInfo.Assembly == ProductionAssembly;

    private static string NormalizeRoute(string? route) => "/" + (route ?? "").Trim('/');

    private static string[] Methods(RouteEndpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        return methods is { Count: > 0 } ? methods.OrderBy(method => method, StringComparer.Ordinal).ToArray() : ["*"];
    }

    private static IEnumerable<Operation> DescribeEndpoint(RouteEndpoint endpoint, ControllerActionDescriptor? action, string profile,
        bool fallbackAuthorization, ModelMetadataProvider modelProvider, JsonSerializerOptions jsonOptions, Dictionary<string, DtoSchema> schemas)
    {
        var version = endpoint.Metadata.GetMetadata<ApiVersionMetadata>();
        var versions = version is null ? ["unversioned"] : version.IsApiVersionNeutral ? ["neutral"] :
            version.Map(ApiVersionMapping.Explicit | ApiVersionMapping.Implicit).DeclaredApiVersions.Select(value => value.ToString()).ToArray();
        Assert.NotEmpty(versions);
        var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
        var authorization = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(data => new AuthorizationMetadata(data.Policy, data.Roles, data.AuthenticationSchemes)).ToArray();
        var parameters = action?.Parameters.OfType<ControllerParameterDescriptor>().Select(parameter =>
        {
            var info = parameter.ParameterInfo;
            var metadata = modelProvider.GetMetadataForParameter(info);
            if (parameter.BindingInfo?.BindingSource != BindingSource.Services && info.ParameterType != typeof(CancellationToken))
                CollectSchema(info.ParameterType, modelProvider, jsonOptions, schemas);
            return new Parameter(parameter.Name, TypeName(info.ParameterType), parameter.BindingInfo?.BindingSource?.Id ?? metadata.BindingSource?.Id ?? "unspecified",
                parameter.BindingInfo?.BinderModelName ?? metadata.BinderModelName, info.IsOptional, info.HasDefaultValue,
                Nullability(new NullabilityInfoContext().Create(info)), metadata.IsRequired, metadata.IsBindingRequired,
                ValidationAttributes(info.GetCustomAttributesData()), ValidatorTypes(metadata));
        }).ToArray() ?? [];
        foreach (var method in Methods(endpoint))
            foreach (var apiVersion in versions)
                yield return new Operation(profile, method, NormalizeRoute(endpoint.RoutePattern.RawText), apiVersion,
                    action is null ? "minimal" : "mvc", action?.ControllerTypeInfo.FullName,
                    action is null ? null : action.ControllerTypeInfo.FullName + "." + action.MethodInfo.Name +
                        "(" + string.Join(",", action.MethodInfo.GetParameters().Select(parameter => TypeName(parameter.ParameterType))) + ")",
                    action?.ControllerTypeInfo.Assembly.GetName().Name ?? endpoint.Metadata.GetMetadata<MethodInfo>()?.Module.Assembly.GetName().Name
                        ?? "not declared in endpoint metadata",
                    anonymous, !anonymous && (authorization.Length > 0 || fallbackAuthorization), authorization,
                    endpoint.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching ?? false,
                    endpoint.Metadata.GetMetadata<ISuppressLinkGenerationMetadata>()?.SuppressLinkGeneration ?? false, parameters);
    }

    private static void CollectSchema(Type type, ModelMetadataProvider provider, JsonSerializerOptions jsonOptions, Dictionary<string, DtoSchema> schemas)
    {
        if (type.IsArray) { CollectSchema(type.GetElementType()!, provider, jsonOptions, schemas); return; }
        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments()) CollectSchema(argument, provider, jsonOptions, schemas);
        }
        if (type.IsEnum || type.IsPrimitive || type.Namespace?.StartsWith("RoadGuardSystem.", StringComparison.Ordinal) != true) return;
        var name = TypeName(type);
        if (schemas.ContainsKey(name)) return;
        // Insert before walking children, so recursive DTOs cannot recurse forever.
        schemas.Add(name, new DtoSchema(name, typeof(IValidatableObject).IsAssignableFrom(type), ValidationAttributes(type.GetCustomAttributesData()), []));
        var metadata = provider.GetMetadataForType(type);
        var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0)
            .OrderBy(property => property.Name, StringComparer.Ordinal).Select(property =>
            {
                var fieldMetadata = metadata.Properties.FirstOrDefault(candidate => candidate.PropertyName == property.Name);
                var constructorAttributes = type.GetConstructors().SelectMany(constructor => constructor.GetParameters())
                    .Where(parameter => string.Equals(parameter.Name, property.Name, StringComparison.OrdinalIgnoreCase) && parameter.ParameterType == property.PropertyType)
                    .SelectMany(parameter => ValidationAttributes(parameter.GetCustomAttributesData())).Distinct().OrderBy(value => value, StringComparer.Ordinal).ToArray();
                CollectSchema(property.PropertyType, provider, jsonOptions, schemas);
                return new DtoProperty(property.Name,
                    property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? jsonOptions.PropertyNamingPolicy?.ConvertName(property.Name) ?? property.Name,
                    TypeName(property.PropertyType), Nullability(new NullabilityInfoContext().Create(property)),
                    fieldMetadata?.BindingSource?.Id, fieldMetadata?.BinderModelName, fieldMetadata?.IsRequired, fieldMetadata?.IsBindingRequired,
                    fieldMetadata?.IsBindingAllowed, property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition.ToString(),
                    ValidationAttributes(property.GetCustomAttributesData()), constructorAttributes, fieldMetadata is null ? [] : ValidatorTypes(fieldMetadata));
            }).ToArray();
        schemas[name] = schemas[name] with { Properties = fields };
    }

    private static string[] ValidatorTypes(ModelMetadata metadata) => metadata.ValidatorMetadata.OfType<ValidationAttribute>()
        .Select(attribute => attribute.GetType().FullName!).Distinct().OrderBy(value => value, StringComparer.Ordinal).ToArray();

    private static string[] ValidationAttributes(IEnumerable<CustomAttributeData> attributes) => attributes
        .Where(attribute => typeof(ValidationAttribute).IsAssignableFrom(attribute.AttributeType) ||
            attribute.AttributeType == typeof(JsonRequiredAttribute) || attribute.AttributeType == typeof(JsonUnmappedMemberHandlingAttribute) ||
            attribute.AttributeType.FullName == "System.Runtime.CompilerServices.RequiredMemberAttribute")
        .Select(attribute => attribute.ToString()).OrderBy(value => value, StringComparer.Ordinal).ToArray();

    private static string TypeName(Type type) => type.FullName ?? type.Name;

    private static NullabilityMetadata Nullability(NullabilityInfo info) => new(info.ReadState.ToString(), info.WriteState.ToString(),
        info.ElementType is null ? null : Nullability(info.ElementType), info.GenericTypeArguments.Select(Nullability).ToArray());

    private void WriteOptionalInventory(string serialized)
    {
        var requested = Environment.GetEnvironmentVariable("RG_VALIDATION_INVENTORY_PATH");
        if (string.IsNullOrWhiteSpace(requested)) return;
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !(File.Exists(Path.Combine(root.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(root.FullName, "RoadGuardSystem.API"))))
            root = root.Parent;
        Assert.NotNull(root);
        var repositoryRoot = root?.FullName ?? throw new InvalidOperationException("Inventory checkout root was not found.");
        var scratch = Path.GetFullPath(Path.Combine(repositoryRoot, "scratch")) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(requested, repositoryRoot);
        Assert.True(path.StartsWith(scratch, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase),
            "RG_VALIDATION_INVENTORY_PATH must name a .json file under this checkout's scratch directory.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, serialized);
        output.WriteLine("Inventory JSON: " + Path.GetRelativePath(repositoryRoot, path));
    }

    private sealed record AuthorizationMetadata(string? Policy, string? Roles, string? AuthenticationSchemes);
    private sealed record NullabilityMetadata(string ReadState, string WriteState, NullabilityMetadata? ElementType, NullabilityMetadata[] GenericArguments);
    private sealed record Parameter(string Name, string Type, string BindingSource, string? BinderName, bool IsOptional, bool HasDefaultValue,
        NullabilityMetadata Nullability, bool MvcIsRequired, bool MvcIsBindingRequired, string[] ValidationAttributes, string[] MvcValidatorTypes);
    private sealed record Operation(string Profile, string HttpMethod, string RouteTemplate, string ApiVersion, string Kind, string? Controller,
        string? Action, string SourceAssembly, bool AllowAnonymous, bool AuthorizationRequired, AuthorizationMetadata[] Authorization,
        bool SuppressMatching, bool SuppressLinkGeneration, Parameter[] Parameters);
    private sealed record DtoSchema(string Type, bool ImplementsIValidatableObject, string[] ValidationAttributes, DtoProperty[] Properties);
    private sealed record DtoProperty(string Name, string JsonName, string Type, NullabilityMetadata Nullability, string? BindingSource,
        string? BinderName, bool? MvcIsRequired, bool? MvcIsBindingRequired, bool? MvcIsBindingAllowed, string? JsonIgnoreCondition,
        string[] ValidationAttributes, string[] ConstructorParameterValidationAttributes, string[] MvcValidatorTypes);
}
