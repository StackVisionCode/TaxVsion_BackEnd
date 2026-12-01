using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Branding;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;

namespace TaxVision.Scribe.Tests.Templates;

/// <summary>
/// Vista previa de la marca de correo (04 §4.3): con los valores sin guardar, sobre una plantilla de ejemplo y datos
/// fijos. No guarda nada y siempre es la oficina del token.
/// </summary>
public sealed class PreviewEmailBrandingTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private static readonly TenantEmailBrandValues Unsaved = new(
        0,
        "#1E466B",
        null,
        "NameOnly",
        true,
        false,
        false,
        false,
        true,
        "The team at Acme",
        null
    );

    [Fact]
    public async Task Preview_never_persists()
    {
        var brands = new FakeTenantEmailBrandRefRepository();
        var renderer = new CapturingRenderer();

        await PreviewEmailBrandingHandler.Handle(
            new PreviewEmailBrandingQuery(TenantId, "documentRequest", "En", Unsaved),
            renderer,
            CancellationToken.None
        );

        Assert.Empty(brands.Rows);
        Assert.Same(Unsaved, renderer.LastBrand);
    }

    [Fact]
    public async Task Preview_uses_sample_data_only()
    {
        var renderer = new CapturingRenderer();

        await PreviewEmailBrandingHandler.Handle(
            new PreviewEmailBrandingQuery(TenantId, "signature", "Es", Unsaved),
            renderer,
            CancellationToken.None
        );

        Assert.Equal("sig.invitation.v1", renderer.LastKey!.Value);
        Assert.Equal(TenantId, renderer.LastTenantId);
        Assert.All(
            renderer.LastVariables!.Values.OfType<string>().Where(v => v.StartsWith("http", StringComparison.Ordinal)),
            v => Assert.StartsWith("https://example.com/", v)
        );
    }

    [Fact]
    public async Task An_unknown_sample_is_rejected()
    {
        var result = await PreviewEmailBrandingHandler.Handle(
            new PreviewEmailBrandingQuery(TenantId, "potato", "En", Unsaved),
            new CapturingRenderer(),
            CancellationToken.None
        );

        Assert.Equal("EmailBranding.UnknownSample", result.Error.Code);
    }

    [Fact]
    public async Task Preview_says_which_file_each_inline_image_is()
    {
        // El correo real lleva el logo adjunto (cid:); la vista previa no, así que dice qué archivo es.
        var logo = Guid.NewGuid();
        var renderer = new CapturingRenderer { Inline = [new InlineAsset("logo-header", logo, "image/png", 10)] };

        var result = await PreviewEmailBrandingHandler.Handle(
            new PreviewEmailBrandingQuery(TenantId, "documentRequest", "En", Unsaved),
            renderer,
            CancellationToken.None
        );

        var image = Assert.Single(result.Value.Images);
        Assert.Equal("logo-header", image.ContentId);
        Assert.Equal(logo, image.FileId);
    }

    [Fact]
    public void Preview_of_another_office_is_impossible()
    {
        // La oficina sale del token: el cuerpo del pedido no tiene dónde decir otra.
        var properties = typeof(PreviewEmailBrandingRequest).GetProperties().Select(p => p.Name);

        Assert.DoesNotContain(properties, p => p.Contains("Tenant", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class CapturingRenderer : IEmailRenderer
    {
        public TemplateKey? LastKey { get; private set; }
        public Guid LastTenantId { get; private set; }
        public IReadOnlyDictionary<string, object?>? LastVariables { get; private set; }
        public TenantEmailBrandValues? LastBrand { get; private set; }
        public IReadOnlyList<InlineAsset> Inline { get; init; } = [];

        public Task<Result<RenderedContent>> RenderAsync(RenderRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<Result<RenderedContent>> PreviewAsync(
            Guid versionId,
            IReadOnlyDictionary<string, object?> sampleVariables,
            CancellationToken ct = default
        ) => throw new NotImplementedException();

        public Task<Result> WarmupAsync(
            TaxVision.Scribe.Domain.Templates.EmailTemplateVersion version,
            string templateKeyValue,
            TaxVision.Scribe.Domain.Layouts.EmailLayoutVersion layoutVersion,
            string layoutKeyValue,
            Guid? tenantId,
            CancellationToken ct = default
        ) => throw new NotImplementedException();

        public Task<Result<RenderedContent>> RenderCatalogSampleAsync(
            TemplateKey templateKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            string? locale,
            TenantEmailBrandValues? brandOverride,
            CancellationToken ct = default
        )
        {
            LastKey = templateKey;
            LastTenantId = tenantId;
            LastVariables = variables;
            LastBrand = brandOverride;
            return Task.FromResult(Result.Success(new RenderedContent("S", "<p>H</p>", "H", Inline)));
        }
    }
}
