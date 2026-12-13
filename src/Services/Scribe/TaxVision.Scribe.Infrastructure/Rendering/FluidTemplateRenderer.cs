using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildingBlocks.Platform;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using BuildingBlocks.TimeZones;
using Fluid;
using Fluid.Values;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.Layouts;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Infrastructure.Observability;

namespace TaxVision.Scribe.Infrastructure.Rendering;

/// <summary>
/// Motor de render: resuelve EventKey→TemplateKey, carga la version Published + su layout pinned,
/// y renderiza con Fluid (Liquid sandboxed). Cache de 2 niveles para evitar el round-trip a
/// CloudStorage en cada envío: L1 (MemoryCache, in-proc, guarda el <see cref="IFluidTemplate"/> ya
/// parseado) y L2 (Redis, guarda el texto fuente crudo — ver <see cref="ITemplateSourceCache"/>).
/// El layout SÍ se parsea y renderiza con Fluid (a diferencia de la primera versión de Fase 4): la
/// Fase 4.6 reveló que el layout necesita variables propias (current_year, tenant_name,
/// tenant_logo_missing) además de {{ body }}, así que un replace por regex no alcanza. El body ya
/// renderizado se inyecta como variable <c>body</c> y el layout debe imprimirlo con
/// <c>{{ body | raw }}</c> (filtro Liquid estándar) para no doble-escaparlo — el resto de las
/// variables del layout SÍ se auto-escapan normalmente.
/// </summary>
public sealed partial class FluidTemplateRenderer(
    EventTemplateResolver eventTemplateResolver,
    IEmailTemplateRepository templateRepository,
    IEmailLayoutRepository layoutRepository,
    IPublishedTemplateReader publishedTemplates,
    ICloudStorageClient cloudStorageClient,
    ILogoResolver logoResolver,
    ITenantProfileRefRepository tenantProfiles,
    IPlatformSettings platform,
    IMemoryCache l1Cache,
    ITemplateSourceCache l2Cache,
    ILogger<FluidTemplateRenderer> logger,
    ITenantTimeZoneResolver? officeZones = null,
    IOptions<ScribeRenderingOptions>? renderingOptions = null,
    TemplateKeyPolicy? keyPolicy = null,
    ITenantEmailBrandRefRepository? emailBrands = null
) : IEmailRenderer
{
    // Topes de tamaño de fuente y de salida (03 §11); sin configuración, los valores por defecto del código.
    private readonly ScribeRenderingOptions _limits = renderingOptions?.Value ?? new();
    private static readonly FluidParser Parser = new();
    private static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(5);
    private static readonly TemplateOptions Options = CreateOptions();

    private static TemplateOptions CreateOptions()
    {
        var options = new TemplateOptions { MaxRecursion = 100, MaxSteps = 10000 };
        // P18: otros formatos de una fecha tipada. Si llega texto (emisor viejo), lo devuelven tal cual.
        options.Filters.AddFilter("office_date", (input, _, _) => Zoned(input, date => date.DateText()));
        options.Filters.AddFilter("office_time", (input, _, _) => Zoned(input, date => date.TimeText()));
        options.Filters.AddFilter(
            "office_deadline",
            (input, _, _) => Zoned(input, date => date.Deadline(DateTime.UtcNow))
        );
        return options;
    }

    private static ValueTask<FluidValue> Zoned(FluidValue input, Func<ZonedDate, string> format) =>
        new(input.ToObjectValue() is ZonedDate date ? new StringValue(format(date)) : input);

    // El layout de la oficina. Quien renderiza sobre él lleva el logo del tenant, no el del sistema.
    private const string TenantLayoutKey = "tenant-base";

    /// <summary>
    /// De quién es el logo. Lo decide el LAYOUT, no el scope de la plantilla: <c>tenant-base</c> es la
    /// cáscara de la oficina, así que su header lleva el logo de la oficina aunque la plantilla sea
    /// System (una sola plantilla sembrada sirve a todas). Fuera de ahí se respeta lo que pidió el caller.
    /// </summary>
    private static (LogoScope Scope, Guid? TenantId) ResolveLogoOwner(
        string layoutKey,
        LogoScope requested,
        Guid? requestTenantId,
        Guid? templateTenantId
    ) =>
        layoutKey == TenantLayoutKey
            ? (LogoScope.Tenant, requestTenantId ?? templateTenantId)
            : (requested, templateTenantId);

    public async Task<Result<RenderedContent>> RenderAsync(RenderRequest request, CancellationToken ct = default)
    {
        var templateKey = await eventTemplateResolver.ResolveAsync(
            request.EventKey,
            request.TenantId,
            request.Locale,
            ct
        );
        if (templateKey is null)
            return Result.Failure<RenderedContent>(
                new Error("EmailRenderer.NoMapping", $"No template is mapped for event '{request.EventKey.Value}'.")
            );

        var templateResult = await publishedTemplates.GetByKeyAsync(templateKey, request.TenantId, ct);
        // Un override del tenant de otro canal no reemplaza a la plantilla del sistema de este canal.
        if (
            templateResult.IsSuccess
            && templateResult.Value.TenantId is not null
            && templateResult.Value.Channel != request.Channel
        )
            templateResult = await publishedTemplates.GetByKeyAsync(templateKey, null, ct);
        if (templateResult.IsFailure)
            return Result.Failure<RenderedContent>(templateResult.Error);

        var template = templateResult.Value;
        if (template.Version is not { } version)
            return Result.Failure<RenderedContent>(
                new Error(
                    "EmailRenderer.NoPublishedVersion",
                    $"Template '{templateKey.Value}' has no published version."
                )
            );

        if (template.Channel != request.Channel)
            return Result.Failure<RenderedContent>(
                new Error("EmailRenderer.Channel", "The requested channel does not match the template channel.")
            );

        var readerZone = await ReaderZoneAsync(request, ct);
        var variables = NormalizeVariables(request.Variables, readerZone, request.Locale?.Value);
        if (request.Channel == TemplateChannel.Push)
            return await RenderPushAsync(templateKey.Value, template.TenantId, version, variables, ct);

        var layoutResult = await publishedTemplates.GetPinnedLayoutAsync(
            version.LayoutId!.Value,
            version.LayoutVersionNumber!.Value,
            ct
        );
        if (layoutResult.IsFailure)
            return Result.Failure<RenderedContent>(layoutResult.Error);

        var layoutKey = layoutResult.Value.LayoutKey;
        if (layoutResult.Value.Version is not { } layoutVersion)
            return Result.Failure<RenderedContent>(
                new Error(
                    "EmailRenderer.LayoutVersionNotFound",
                    $"Layout version {version.LayoutVersionNumber} was not found for layout '{layoutKey}'."
                )
            );

        logger.LogDebug(
            "Rendering event {EventKey} as template {TemplateKey} v{VersionNumber}.",
            request.EventKey.Value,
            templateKey.Value,
            version.VersionNumber
        );

        var logoOwner = ResolveLogoOwner(layoutKey, request.LogoScope, request.TenantId, template.TenantId);
        var sender = ResolveSender(templateKey.Value, layoutKey, template.DispatchScopeOverride);
        if (logoOwner.Scope != LogoScope.Tenant && DeclaresOfficeName(version))
            variables = await WithOfficeNameIfMissingAsync(variables, request.TenantId, ct);

        var rendered = await RenderVersionAsync(
            templateKey.Value,
            template.Scope.ToString(),
            version,
            layoutKey,
            layoutVersion,
            template.TenantId,
            request.Locale?.Value,
            logoOwner.Scope,
            logoOwner.TenantId,
            request.Audience,
            sender.DispatchScope,
            variables,
            ct
        );
        return rendered.IsSuccess
            ? Result.Success(
                rendered.Value with
                {
                    SenderPolicy = sender.Policy,
                    EvidenceVariables = RenderEvidence.From(version, request.Variables),
                }
            )
            : rendered;
    }

    public async Task<Result<RenderedContent>> PreviewAsync(
        Guid versionId,
        IReadOnlyDictionary<string, object?> sampleVariables,
        CancellationToken ct = default
    )
    {
        var versionResult = await templateRepository.GetVersionByIdAsync(versionId, ct);
        if (versionResult.IsFailure)
            return Result.Failure<RenderedContent>(versionResult.Error);
        var (template, version) = versionResult.Value;

        if (template.Channel == TemplateChannel.Push)
            return await RenderPushAsync(
                template.TemplateKey.Value,
                template.TenantId,
                version,
                NormalizeVariables(sampleVariables),
                ct
            );

        var layoutResult = await layoutRepository.GetByIdAsync(version.LayoutId!.Value, ct);
        if (layoutResult.IsFailure)
            return Result.Failure<RenderedContent>(layoutResult.Error);

        var layoutVersion = layoutResult.Value.Versions.FirstOrDefault(v =>
            v.VersionNumber == version.LayoutVersionNumber!.Value
        );
        if (layoutVersion is null)
            return Result.Failure<RenderedContent>(
                new Error(
                    "EmailRenderer.LayoutVersionNotFound",
                    $"Layout version {version.LayoutVersionNumber} was not found for layout '{layoutResult.Value.LayoutKey.Value}'."
                )
            );

        var logoOwner = ResolveLogoOwner(
            layoutResult.Value.LayoutKey.Value,
            template.TenantId is null ? LogoScope.System : LogoScope.Tenant,
            template.TenantId,
            template.TenantId
        );

        var sender = ResolveSender(
            template.TemplateKey.Value,
            layoutResult.Value.LayoutKey.Value,
            template.DispatchScopeOverride
        );
        var preview = await RenderVersionAsync(
            template.TemplateKey.Value,
            template.Scope.ToString(),
            version,
            layoutResult.Value.LayoutKey.Value,
            layoutVersion,
            template.TenantId,
            locale: null,
            logoOwner.Scope,
            logoOwner.TenantId,
            // La vista previa del editor se ve como la ve el equipo.
            RenderAudience.Staff,
            sender.DispatchScope,
            NormalizeVariables(sampleVariables),
            ct
        );
        return preview.IsSuccess ? Result.Success(preview.Value with { SenderPolicy = sender.Policy }) : preview;
    }

    /// <summary>
    /// SCR-PB: renderiza una plantilla de SISTEMA con datos de ejemplo para la oficina del token (catálogo y vista
    /// previa de la marca). Nunca lee una fila de oficina ni persiste nada; la marca es la guardada o, en la vista
    /// previa, la que viene sin guardar.
    /// </summary>
    public async Task<Result<RenderedContent>> RenderCatalogSampleAsync(
        TemplateKey templateKey,
        Guid tenantId,
        IReadOnlyDictionary<string, object?> variables,
        string? locale,
        TenantEmailBrandValues? brandOverride,
        CancellationToken ct = default
    )
    {
        var templateResult = await publishedTemplates.GetByKeyAsync(templateKey, null, ct);
        if (templateResult.IsFailure)
            return Result.Failure<RenderedContent>(templateResult.Error);
        var template = templateResult.Value;
        if (template.Version is not { } version || template.Channel != TemplateChannel.Email)
            return Result.Failure<RenderedContent>(
                new Error(
                    "EmailRenderer.NoPublishedVersion",
                    $"Template '{templateKey.Value}' has no published email version."
                )
            );

        var layoutResult = await publishedTemplates.GetPinnedLayoutAsync(
            version.LayoutId!.Value,
            version.LayoutVersionNumber!.Value,
            ct
        );
        if (layoutResult.IsFailure || layoutResult.Value.Version is not { } layoutVersion)
            return Result.Failure<RenderedContent>(
                layoutResult.IsFailure
                    ? layoutResult.Error
                    : new Error("EmailRenderer.LayoutVersionNotFound", "The pinned layout version was not found.")
            );

        var layoutKey = layoutResult.Value.LayoutKey;
        var logoOwner = ResolveLogoOwner(layoutKey, LogoScope.System, tenantId, null);
        var sender = ResolveSender(templateKey.Value, layoutKey, template.DispatchScopeOverride);
        var rendered = await RenderVersionAsync(
            templateKey.Value,
            template.Scope.ToString(),
            version,
            layoutKey,
            layoutVersion,
            null,
            locale,
            logoOwner.Scope,
            logoOwner.TenantId,
            RenderAudience.Client,
            sender.DispatchScope,
            NormalizeVariables(variables, null, locale),
            ct,
            brandOverride
        );
        return rendered.IsSuccess ? Result.Success(rendered.Value with { SenderPolicy = sender.Policy }) : rendered;
    }

    /// <summary>
    /// Sube a caché (L1 parseado + L2 fuente) el body/text/layout de una versión Published sin
    /// renderizar nada — usado por <c>TemplateWarmupService</c> al arranque (Fase 6) para que el
    /// primer envío real de cada template no pague el round-trip a CloudStorage.
    /// </summary>
    public async Task<Result> WarmupAsync(
        EmailTemplateVersion version,
        string templateKeyValue,
        EmailLayoutVersion layoutVersion,
        string layoutKeyValue,
        Guid? tenantId,
        CancellationToken ct = default
    )
    {
        var tenantIdForToken = tenantId ?? PlatformTenant.Id;

        if (version.HtmlFileId is { } htmlFileId)
        {
            var bodyResult = await GetOrParseTemplateAsync(
                BuildCacheKey(tenantId, templateKeyValue, version.VersionNumber, "html"),
                htmlFileId,
                tenantIdForToken,
                ct
            );
            if (bodyResult.IsFailure)
                return Result.Failure(bodyResult.Error);
        }

        if (version.TextFileId is { } textFileId)
        {
            var textResult = await GetOrParseTemplateAsync(
                BuildCacheKey(tenantId, templateKeyValue, version.VersionNumber, "text"),
                textFileId,
                tenantIdForToken,
                ct
            );
            if (textResult.IsFailure)
                return Result.Failure(textResult.Error);
        }

        var layoutResult = await GetOrParseLayoutTemplateAsync(
            BuildCacheKey(tenantId, layoutKeyValue, layoutVersion.VersionNumber, "layout"),
            layoutVersion.HtmlFileId,
            tenantIdForToken,
            ct
        );
        return layoutResult.IsFailure ? Result.Failure(layoutResult.Error) : Result.Success();
    }

    // templateTenantId = dueño de la plantilla resuelta (override del tenant o null si es System): la caché y
    // el token de descarga son de ese dueño, igual que en el email, para que un override no sirva a otro tenant.
    private async Task<Result<RenderedContent>> RenderPushAsync(
        string templateKey,
        Guid? templateTenantId,
        EmailTemplateVersion version,
        IReadOnlyDictionary<string, object?> variables,
        CancellationToken ct
    )
    {
        if (version.TextFileId is not { } textFileId)
            return Result.Failure<RenderedContent>(
                new Error("EmailRenderer.TextRequired", "Push templates require text content.")
            );
        variables = WithPlatformVariables(variables);
        if (!Parser.TryParse(version.Subject, out var subjectTemplate, out var subjectError))
            return Result.Failure<RenderedContent>(new Error("EmailRenderer.Parse", subjectError));
        var subject = await RenderTemplateAsync(subjectTemplate, variables, htmlEncode: false, ct);
        if (subject.IsFailure)
            return Result.Failure<RenderedContent>(subject.Error);
        var textTemplate = await GetOrParseTemplateAsync(
            BuildCacheKey(templateTenantId, templateKey, version.VersionNumber, "push"),
            textFileId,
            templateTenantId ?? PlatformTenant.Id,
            ct
        );
        if (textTemplate.IsFailure)
            return Result.Failure<RenderedContent>(textTemplate.Error);
        var text = await RenderTemplateAsync(textTemplate.Value.Template, variables, htmlEncode: false, ct);
        if (text.IsFailure)
            return Result.Failure<RenderedContent>(text.Error);
        if (subject.Value.Length > 65 || text.Value.Length > 180)
            return Result.Failure<RenderedContent>(
                new Error("EmailRenderer.PushLength", "Rendered push title or body exceeds its limit.")
            );
        return Result.Success(
            new RenderedContent(
                subject.Value,
                string.Empty,
                text.Value,
                [],
                DispatchScopes.System,
                templateKey,
                version.VersionNumber
            )
        );
    }

    private async Task<Result<RenderedContent>> RenderVersionAsync(
        string templateKeyValue,
        string scope,
        EmailTemplateVersion version,
        string layoutKeyValue,
        EmailLayoutVersion layoutVersion,
        Guid? tenantId,
        string? locale,
        LogoScope logoScope,
        Guid? logoTenantId,
        RenderAudience audience,
        string dispatchScope,
        IReadOnlyDictionary<string, object?> variables,
        CancellationToken ct,
        TenantEmailBrandValues? brandOverride = null
    )
    {
        using var activity = ScribeTelemetry.ActivitySource.StartActivity("scribe.render");
        activity?.SetTag("template_key", templateKeyValue);
        activity?.SetTag("scope", scope);
        activity?.SetTag("tenant", tenantId?.ToString() ?? "system");

        var stopwatch = Stopwatch.StartNew();
        var worstCacheLayer = CacheLayer.L1;
        try
        {
            var result = await RenderVersionCoreAsync(
                templateKeyValue,
                version,
                layoutKeyValue,
                layoutVersion,
                tenantId,
                locale,
                logoScope,
                logoTenantId,
                audience,
                dispatchScope,
                variables,
                layer => worstCacheLayer = WorstOf(worstCacheLayer, layer),
                ct,
                brandOverride
            );
            activity?.SetTag("otel.status_code", result.IsSuccess ? "OK" : "ERROR");
            if (result.IsFailure)
                activity?.SetTag("error.message", result.Error.Message);
            return result;
        }
        finally
        {
            stopwatch.Stop();
            ScribeTelemetry.RecordRenderRequest(
                templateKeyValue,
                scope,
                CacheLayerName(worstCacheLayer),
                tenantId?.ToString() ?? "system"
            );
            ScribeTelemetry.RecordRenderDuration(templateKeyValue, stopwatch.Elapsed.TotalSeconds);
        }
    }

    private async Task<Result<RenderedContent>> RenderVersionCoreAsync(
        string templateKeyValue,
        EmailTemplateVersion version,
        string layoutKeyValue,
        EmailLayoutVersion layoutVersion,
        Guid? tenantId,
        string? locale,
        LogoScope logoScope,
        Guid? logoTenantId,
        RenderAudience audience,
        string dispatchScope,
        IReadOnlyDictionary<string, object?> variables,
        Action<CacheLayer> reportCacheLayer,
        CancellationToken ct,
        TenantEmailBrandValues? brandOverride = null
    )
    {
        var tenantIdForToken = tenantId ?? PlatformTenant.Id;
        variables = WithPlatformVariables(await WithOfficeNameAsync(variables, logoScope, logoTenantId, ct));
        long? brandVersion = null;
        if (layoutKeyValue == TenantLayoutKey && logoScope == LogoScope.Tenant)
            (variables, brandVersion) = await WithOfficeBrandAsync(variables, logoTenantId, brandOverride, ct);

        if (!Parser.TryParse(version.Subject, out var subjectTemplate, out var subjectParseError))
            return Result.Failure<RenderedContent>(new Error("EmailRenderer.Parse", subjectParseError));
        var subjectResult = await RenderTemplateAsync(subjectTemplate, variables, htmlEncode: false, ct);
        if (subjectResult.IsFailure)
            return Result.Failure<RenderedContent>(subjectResult.Error);

        var bodyTemplateResult = await GetOrParseTemplateAsync(
            BuildCacheKey(tenantId, templateKeyValue, version.VersionNumber, "html"),
            version.HtmlFileId!.Value,
            tenantIdForToken,
            ct
        );
        if (bodyTemplateResult.IsFailure)
            return Result.Failure<RenderedContent>(bodyTemplateResult.Error);
        reportCacheLayer(bodyTemplateResult.Value.CacheLayer);

        var bodyHtmlResult = await RenderTemplateAsync(
            bodyTemplateResult.Value.Template,
            variables,
            htmlEncode: true,
            ct
        );
        if (bodyHtmlResult.IsFailure)
            return Result.Failure<RenderedContent>(bodyHtmlResult.Error);

        var logoAsset = await logoResolver.ResolveAsync(logoScope, logoTenantId, audience, ct);

        var layoutTemplateResult = await GetOrParseLayoutTemplateAsync(
            BuildCacheKey(tenantId, layoutKeyValue, layoutVersion.VersionNumber, "layout"),
            layoutVersion.HtmlFileId,
            tenantIdForToken,
            ct
        );
        if (layoutTemplateResult.IsFailure)
            return Result.Failure<RenderedContent>(layoutTemplateResult.Error);
        reportCacheLayer(layoutTemplateResult.Value.CacheLayer);

        // Solo con la marca de la oficina (tenant-base): las de plataforma nunca cambian de color.
        var bodyHtml = brandVersion is null
            ? bodyHtmlResult.Value
            : OfficeBrandVariables.PaintBody(bodyHtmlResult.Value, variables);
        var layoutVariables = BuildLayoutVariables(
            variables,
            bodyHtml,
            logoAsset.IsFallback,
            subjectResult.Value,
            await ResolvePreheaderAsync(version, variables, subjectResult.Value, ct),
            locale
        );
        var finalHtmlResult = await RenderTemplateAsync(
            layoutTemplateResult.Value.Template,
            layoutVariables,
            htmlEncode: true,
            ct
        );
        if (finalHtmlResult.IsFailure)
            return Result.Failure<RenderedContent>(finalHtmlResult.Error);

        var textResult = await ResolveTextAsync(
            version.TextFileId,
            tenantId,
            templateKeyValue,
            version.VersionNumber,
            tenantIdForToken,
            variables,
            finalHtmlResult.Value,
            reportCacheLayer,
            ct
        );
        if (textResult.IsFailure)
            return Result.Failure<RenderedContent>(textResult.Error);

        // Solo se adjunta si el layout de verdad lo referencia. Dos condiciones:
        // - Guid.Empty = el SystemAssetRef no esta sembrado todavia; no referenciar un FileId que no existe.
        // - tenant-base con IsFallback (sin logo, o SVG) toma la rama del wordmark y nunca usa el cid:
        //   adjuntarlo igual deja una parte huerfana que algunos clientes listan como adjunto.
        var layoutUsesCid = layoutKeyValue != TenantLayoutKey || !logoAsset.IsFallback;
        var inlineAssets = new List<InlineAsset>();
        if (logoAsset.CloudStorageFileId != Guid.Empty && layoutUsesCid)
            inlineAssets.Add(
                new(
                    "logo-header",
                    logoAsset.CloudStorageFileId,
                    logoAsset.ContentType,
                    logoAsset.SizeBytes,
                    // El logo de respaldo es de la plataforma aunque el correo sea de la oficina.
                    logoScope == LogoScope.Tenant
                    && !logoAsset.IsFallback
                        ? logoTenantId ?? PlatformTenant.Id
                        : PlatformTenant.Id
                )
            );

        return Result.Success(
            new RenderedContent(
                subjectResult.Value,
                finalHtmlResult.Value,
                textResult.Value,
                inlineAssets,
                dispatchScope,
                templateKeyValue,
                version.VersionNumber,
                layoutVersion.VersionNumber,
                BrandVersion: brandVersion
            )
        );
    }

    /// <summary>
    /// De quién sale el correo (SCR-004): lo decide la política declarada de la clave, no el layout. El ajuste de
    /// PlatformAdmin solo restringe. Una clave fuera del catálogo conserva la regla anterior (por layout).
    /// </summary>
    private (string DispatchScope, string Policy) ResolveSender(
        string templateKeyValue,
        string layoutKey,
        string? templateOverride
    )
    {
        var key = TemplateKey.Create(templateKeyValue);
        if (key.IsSuccess && keyPolicy?.SenderPolicyFor(key.Value) is { } declared)
        {
            var effective = DispatchScopeOverrideRule.Effective(declared, templateOverride);
            var scope =
                effective == SenderPolicy.OfficePreferred ? DispatchScopes.TenantPreferred : DispatchScopes.System;
            return (scope, effective.ToString());
        }

        var legacy =
            templateOverride ?? (layoutKey == TenantLayoutKey ? DispatchScopes.TenantPreferred : DispatchScopes.System);
        var legacyPolicy =
            legacy == DispatchScopes.TenantPreferred ? SenderPolicy.OfficePreferred
            : layoutKey == TenantLayoutKey ? SenderPolicy.SystemBranded
            : SenderPolicy.SystemOnly;
        return (legacy, legacyPolicy.ToString());
    }

    /// <summary>
    /// SCR-PB: la marca de correo de la oficina (proyección, o la de la vista previa) como variables ya validadas para
    /// <c>tenant-base</c>. Sin marca guardada no agrega nada: el correo sale igual que antes.
    /// </summary>
    private async Task<(IReadOnlyDictionary<string, object?> Variables, long? BrandVersion)> WithOfficeBrandAsync(
        IReadOnlyDictionary<string, object?> variables,
        Guid? officeId,
        TenantEmailBrandValues? brandOverride,
        CancellationToken ct
    )
    {
        if (officeId is not { } id)
            return (variables, null);
        var brand =
            brandOverride ?? (emailBrands is null ? null : (await emailBrands.GetByTenantIdAsync(id, ct))?.ToValues());
        if (brand is null)
            return (variables, null);
        var profile = await tenantProfiles.GetByTenantIdAsync(id, ct);
        return (OfficeBrandVariables.Apply(variables, brand, profile), brand.Version);
    }

    // Solo la plantilla que declara tenant_name lo recibe sobre la cáscara de la plataforma.
    private static bool DeclaresOfficeName(EmailTemplateVersion version) =>
        version.VariableDefinitions.Any(d => string.Equals(d.Name, "tenant_name", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Un correo de sistema de una oficina que declara <c>tenant_name</c> (p. ej. el aviso de contraseña cambiada)
    /// sigue nombrando a la oficina: sale del perfil solo si el caller no lo mandó. No pisa nada.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, object?>> WithOfficeNameIfMissingAsync(
        IReadOnlyDictionary<string, object?> variables,
        Guid? tenantId,
        CancellationToken ct
    )
    {
        if (tenantId is not { } officeId || variables.ContainsKey("tenant_name"))
            return variables;
        var profile = await tenantProfiles.GetByTenantIdAsync(officeId, ct);
        if (profile is null)
            return variables;
        return new Dictionary<string, object?>(variables, StringComparer.OrdinalIgnoreCase)
        {
            ["tenant_name"] = profile.SignatureName,
        };
    }

    /// <summary>
    /// <c>tenant_name</c> lo pone el renderer, no el caller: nombre comercial si la oficina lo cargó, si
    /// no su nombre. Lo usan el asunto, el cuerpo y el layout de oficina (cabecera sin logo y pie), asi
    /// que un caller que se olvide deja el correo sin firma — paso en produccion: "here is your invoice
    /// from ." <c>tenant_address</c> (pie, dirección postal) sale de la proyección solo si el caller no
    /// mandó una. Si la proyeccion todavia no tiene la oficina, vale lo que haya mandado el caller.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, object?>> WithOfficeNameAsync(
        IReadOnlyDictionary<string, object?> variables,
        LogoScope logoScope,
        Guid? logoTenantId,
        CancellationToken ct
    )
    {
        if (logoScope != LogoScope.Tenant || logoTenantId is not { } officeId)
            return variables;

        var profile = await tenantProfiles.GetByTenantIdAsync(officeId, ct);
        if (profile is null)
            return variables;

        var result = new Dictionary<string, object?>(variables, StringComparer.OrdinalIgnoreCase)
        {
            ["tenant_name"] = profile.SignatureName,
        };
        if (
            profile.PostalAddress is { } address
            && (!result.TryGetValue("tenant_address", out var sent) || string.IsNullOrWhiteSpace(sent?.ToString()))
        )
            result["tenant_address"] = address;
        return result;
    }

    /// <summary>
    /// La marca de la plataforma la pone el renderer desde PlatformSettings (Tenant) y PISA lo que mande
    /// el caller: es la misma para todos los correos, y si cada servicio la mandara por su cuenta un
    /// cambio de marca dejaría correos con el nombre viejo. Llega al asunto, al cuerpo y al layout.
    /// </summary>
    private IReadOnlyDictionary<string, object?> WithPlatformVariables(IReadOnlyDictionary<string, object?> variables)
    {
        var settings = platform.Current;
        return new Dictionary<string, object?>(variables, StringComparer.OrdinalIgnoreCase)
        {
            ["product_name"] = settings.BrandName,
            ["platform_legal_name"] = settings.LegalName,
            ["platform_website"] = settings.Website,
            ["platform_support_email"] = settings.SupportEmail,
            ["platform_privacy_url"] = settings.LandingUrl("/privacy"),
            ["platform_address"] = settings.Contact.Address?.SingleLine,
        };
    }

    /// <summary>
    /// El layout recibe las variables del caller más las reservadas que documenta
    /// Scribe_Email_Style_Guide.md §9 — el renderer las calcula, el invocador no las declara: body (el
    /// HTML ya renderizado del template, debe imprimirse con {{ body | raw }}), subject, locale,
    /// tenant_logo_missing (bool), current_year, preheader (la línea de vista previa del div oculto) y
    /// tenant_name cuando el layout es de oficina. Si el caller manda alguna de esas claves igual se pisa.
    /// </summary>
    private static Dictionary<string, object?> BuildLayoutVariables(
        IReadOnlyDictionary<string, object?> requestVariables,
        string bodyHtml,
        bool tenantLogoMissing,
        string subject,
        string preheader,
        string? locale
    )
    {
        var merged = new Dictionary<string, object?>(requestVariables, StringComparer.OrdinalIgnoreCase)
        {
            ["body"] = bodyHtml,
            ["subject"] = subject,
            ["preheader"] = preheader,
            ["locale"] = locale ?? string.Empty,
            ["tenant_logo_missing"] = tenantLogoMissing,
            ["current_year"] = DateTime.UtcNow.Year,
        };
        return merged;
    }

    /// <summary>
    /// Línea de preheader (vista previa en inbox/notificación) que el layout imprime en su div oculto. Se
    /// resuelve: variable 'preheader' del caller si vino no vacía → si no, el DefaultValue de la variable
    /// 'preheader' declarada en el template (la sembramos por template) → si no, el subject. Así los
    /// templates viejos o sin declararla caen al subject sin romperse. Un default con Liquid (rama por
    /// <c>language</c>) se renderiza con las variables del envío; si no parsea, se cae al subject.
    /// </summary>
    private async Task<string> ResolvePreheaderAsync(
        EmailTemplateVersion version,
        IReadOnlyDictionary<string, object?> requestVariables,
        string subject,
        CancellationToken ct
    )
    {
        if (
            requestVariables.TryGetValue("preheader", out var provided)
            && provided is string s
            && !string.IsNullOrWhiteSpace(s)
        )
            return s;

        var definition = version.VariableDefinitions.FirstOrDefault(d =>
            string.Equals(d.Name, "preheader", StringComparison.OrdinalIgnoreCase)
        );
        if (definition is null || string.IsNullOrWhiteSpace(definition.DefaultValue))
            return subject;
        if (!definition.DefaultValue.Contains("{%", StringComparison.Ordinal))
            return definition.DefaultValue;
        if (!Parser.TryParse(definition.DefaultValue, out var template, out _))
            return subject;
        var rendered = await RenderTemplateAsync(template, requestVariables, htmlEncode: false, ct);
        return rendered.IsSuccess && !string.IsNullOrWhiteSpace(rendered.Value) ? rendered.Value.Trim() : subject;
    }

    private async Task<Result<string?>> ResolveTextAsync(
        Guid? textFileId,
        Guid? tenantId,
        string templateKeyValue,
        int versionNumber,
        Guid tenantIdForToken,
        IReadOnlyDictionary<string, object?> variables,
        string finalHtml,
        Action<CacheLayer> reportCacheLayer,
        CancellationToken ct
    )
    {
        if (textFileId is null)
            return Result.Success<string?>(HtmlToText(finalHtml));

        var textTemplateResult = await GetOrParseTemplateAsync(
            BuildCacheKey(tenantId, templateKeyValue, versionNumber, "text"),
            textFileId.Value,
            tenantIdForToken,
            ct
        );
        if (textTemplateResult.IsFailure)
            return Result.Failure<string?>(textTemplateResult.Error);
        reportCacheLayer(textTemplateResult.Value.CacheLayer);

        var textResult = await RenderTemplateAsync(textTemplateResult.Value.Template, variables, htmlEncode: false, ct);
        return textResult.IsFailure
            ? Result.Failure<string?>(textResult.Error)
            : Result.Success<string?>(textResult.Value);
    }

    private async Task<Result<(string Source, CacheLayer CacheLayer)>> GetOrFetchSourceAsync(
        string cacheKey,
        Guid fileId,
        Guid tenantIdForToken,
        CancellationToken ct
    )
    {
        var cached = await l2Cache.GetAsync(cacheKey, ct);
        if (cached is not null)
            return Result.Success((cached, CacheLayer.L2));

        var downloaded = await cloudStorageClient.DownloadTextAsync(fileId, tenantIdForToken, ct);
        if (downloaded.IsFailure)
            return Result.Failure<(string, CacheLayer)>(downloaded.Error);
        // Una fuente que se pasa del tope no se cachea: falla igual en cada intento.
        if (Encoding.UTF8.GetByteCount(downloaded.Value) > _limits.MaxSourceBytes)
            return Result.Failure<(string, CacheLayer)>(
                new Error("EmailRenderer.SourceTooLarge", "Template source exceeds the size limit.")
            );

        await l2Cache.SetAsync(cacheKey, downloaded.Value, ct);
        return Result.Success((downloaded.Value, CacheLayer.Miss));
    }

    private async Task<Result<(IFluidTemplate Template, CacheLayer CacheLayer)>> GetOrParseTemplateAsync(
        string cacheKey,
        Guid fileId,
        Guid tenantIdForToken,
        CancellationToken ct
    )
    {
        if (l1Cache.TryGetValue<IFluidTemplate>(cacheKey, out var cachedTemplate) && cachedTemplate is not null)
            return Result.Success((cachedTemplate, CacheLayer.L1));

        var sourceResult = await GetOrFetchSourceAsync(cacheKey, fileId, tenantIdForToken, ct);
        if (sourceResult.IsFailure)
            return Result.Failure<(IFluidTemplate, CacheLayer)>(sourceResult.Error);

        if (!Parser.TryParse(sourceResult.Value.Source, out var template, out var parseError))
            return Result.Failure<(IFluidTemplate, CacheLayer)>(new Error("EmailRenderer.Parse", parseError));

        l1Cache.Set(cacheKey, template, new MemoryCacheEntryOptions { Size = 1 });
        return Result.Success((template, sourceResult.Value.CacheLayer));
    }

    /// <summary>
    /// Igual que GetOrParseTemplateAsync pero valida que el HTML fuente traiga {{ body }} (con o sin
    /// | raw) antes de parsear — si un layout se publicara sin ese placeholder, el body simplemente
    /// desaparecería en silencio al renderizar; esta validación falla ruidosamente en el primer intento
    /// (cache miss) y en cada reintento posterior, ya que un layout roto nunca llega a cachearse.
    /// </summary>
    private async Task<Result<(IFluidTemplate Template, CacheLayer CacheLayer)>> GetOrParseLayoutTemplateAsync(
        string cacheKey,
        Guid fileId,
        Guid tenantIdForToken,
        CancellationToken ct
    )
    {
        if (l1Cache.TryGetValue<IFluidTemplate>(cacheKey, out var cachedTemplate) && cachedTemplate is not null)
            return Result.Success((cachedTemplate, CacheLayer.L1));

        var sourceResult = await GetOrFetchSourceAsync(cacheKey, fileId, tenantIdForToken, ct);
        if (sourceResult.IsFailure)
            return Result.Failure<(IFluidTemplate, CacheLayer)>(sourceResult.Error);

        if (!BodyPlaceholder().IsMatch(sourceResult.Value.Source))
            return Result.Failure<(IFluidTemplate, CacheLayer)>(
                new Error("EmailLayout.Body", "Layout HTML must contain a {{ body }} placeholder.")
            );

        if (!Parser.TryParse(sourceResult.Value.Source, out var template, out var parseError))
            return Result.Failure<(IFluidTemplate, CacheLayer)>(new Error("EmailRenderer.Parse", parseError));

        l1Cache.Set(cacheKey, template, new MemoryCacheEntryOptions { Size = 1 });
        return Result.Success((template, sourceResult.Value.CacheLayer));
    }

    /// <summary>Nivel de caché que sirvió un artefacto — para <c>scribe_render_requests_total{cache_layer}</c> (Fase 6). Orden = de más a menos rápido.</summary>
    private enum CacheLayer
    {
        L1,
        L2,
        Miss,
    }

    private static CacheLayer WorstOf(CacheLayer a, CacheLayer b) => (CacheLayer)Math.Max((int)a, (int)b);

    private static string CacheLayerName(CacheLayer layer) =>
        layer switch
        {
            CacheLayer.L1 => "l1",
            CacheLayer.L2 => "l2",
            _ => "miss",
        };

    private async Task<Result<string>> RenderTemplateAsync(
        IFluidTemplate template,
        IReadOnlyDictionary<string, object?> variables,
        bool htmlEncode,
        CancellationToken ct
    )
    {
        var context = new TemplateContext(Options);
        foreach (var (key, value) in variables)
            context.SetValue(key, value ?? string.Empty);

        try
        {
            var renderTask = (
                htmlEncode ? template.RenderAsync(context, HtmlEncoder.Default) : template.RenderAsync(context)
            ).AsTask();
            var rendered = await renderTask.WaitAsync(RenderTimeout, ct);
            return Encoding.UTF8.GetByteCount(rendered) > _limits.MaxOutputBytes
                ? Result.Failure<string>(
                    new Error("EmailRenderer.OutputTooLarge", "Rendered content exceeds the size limit.")
                )
                : Result.Success(rendered);
        }
        catch (TimeoutException)
        {
            return Result.Failure<string>(
                new Error("EmailRenderer.Timeout", "Template rendering exceeded the time budget.")
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Result.Failure<string>(new Error("EmailRenderer.Render", ex.Message));
        }
    }

    /// <summary>
    /// El body de /scribe/render deserializa "variables" (IReadOnlyDictionary&lt;string, object?&gt;)
    /// con System.Text.Json — cualquier array u objeto anidado (ej. "offices": [...]) llega como
    /// JsonElement, no como List/Dictionary nativos. Fluid no sabe iterar un JsonElement en un
    /// {% for %}, así que sin esto cualquier variable de tipo lista se renderiza silenciosamente
    /// vacía (los escalares "funcionan" de casualidad porque JsonElement.ToString() ya devuelve el
    /// valor crudo). Se normaliza recursivamente a Dictionary/List/tipos primitivos antes de
    /// pasarlos al TemplateContext.
    /// </summary>
    private static IReadOnlyDictionary<string, object?> NormalizeVariables(
        IReadOnlyDictionary<string, object?> variables,
        ResolvedTimeZone? zone = null,
        string? language = null
    )
    {
        var normalized = new Dictionary<string, object?>(variables.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in variables)
        {
            var plain = value is JsonElement element ? NormalizeJsonElement(element) : value;
            normalized[key] = (object?)TypedDate(plain, zone ?? ResolvedTimeZone.Utc, language) ?? plain;
        }
        return normalized;
    }

    /// <summary>
    /// Fecha tipada en el cable (P18): {"$instant": "...Z"} o {"$date": "YYYY-MM-DD"}. Sale como
    /// <see cref="ZonedDate"/>, que se imprime en la zona de quien lee. Cualquier otra cosa sigue igual.
    /// </summary>
    private static ZonedDate? TypedDate(object? value, ResolvedTimeZone zone, string? language)
    {
        if (value is not IDictionary<string, object?> { Count: 1 } marker)
            return null;
        var (kind, raw) = marker.First();
        var text = raw as string;
        if (
            kind == "$instant"
            && DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var instant
            )
        )
            return ZonedDate.Instant(instant, zone, language);
        if (
            kind == "$date"
            && DateOnly.TryParseExact(
                text,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date
            )
        )
            return ZonedDate.Civil(date, language);
        return null;
    }

    /// <summary>Zona de quien lee: la pedida, si es válida; si no, la de la oficina; sin oficina, UTC (que el formato rotula).</summary>
    private async Task<ResolvedTimeZone> ReaderZoneAsync(RenderRequest request, CancellationToken ct)
    {
        if (IanaTimeZone.TryFindTimeZone(request.TimeZoneId, out _))
            return ResolvedTimeZone.Resolve(request.TimeZoneId);
        if (request.TenantId is { } tenantId && officeZones is not null)
            return await officeZones.ResolveAsync(tenantId, ct);
        return ResolvedTimeZone.Utc;
    }

    private static object? NormalizeJsonElement(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Object => element
                .EnumerateObject()
                .ToDictionary(p => p.Name, p => NormalizeJsonElement(p.Value), StringComparer.OrdinalIgnoreCase),
            JsonValueKind.Array => element.EnumerateArray().Select(NormalizeJsonElement).ToList(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };

    // Fallback text/plain cuando el template no trae su propio cuerpo de texto. Antes de pelar los tags hay
    // que quitar el CONTENIDO de <head> (<title>, <style>), los comentarios (incluye el condicional MSO
    // <!--[if mso]>…<![endif]--> con su <style> y su <o:PixelsPerInch>96</o:PixelsPerInch>) y cualquier
    // <style>/<script> del body — ese texto no es visible en el HTML, pero sin esto se cuela como cuerpo de
    // texto plano y Gmail lo muestra en la notificación (el CSS, "TaxProffice", "96"…).
    private static string HtmlToText(string html)
    {
        var stripped = HtmlCommentRegex().Replace(html, " ");
        stripped = HeadRegex().Replace(stripped, " ");
        stripped = StyleOrScriptRegex().Replace(stripped, " ");
        return WebUtility.HtmlDecode(WhitespaceRegex().Replace(TagRegex().Replace(stripped, " "), " ")).Trim();
    }

    private static string BuildCacheKey(Guid? tenantId, string identifier, int versionNumber, string kind) =>
        $"scribe:{tenantId?.ToString() ?? "system"}:{identifier}:{versionNumber}:{kind}";

    [GeneratedRegex(@"\{\{\s*body(\s*\|[^}]*)?\s*\}\}", RegexOptions.IgnoreCase)]
    private static partial Regex BodyPlaceholder();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"<head\b[^>]*>.*?</head>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeadRegex();

    [GeneratedRegex(@"<(style|script)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StyleOrScriptRegex();
}
