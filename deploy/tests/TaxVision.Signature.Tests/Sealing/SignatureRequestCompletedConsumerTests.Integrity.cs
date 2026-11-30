using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Application.Sealing;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Integridad al sellar: nunca se sella un original cuyos bytes no dan el hash verificado. Sello de tiempo: un TSA
/// caído se reintenta y, en el último intento, el documento se sella B-B con el nivel registrado.
/// </summary>
public sealed partial class SignatureRequestCompletedConsumerTests
{
    [Fact]
    public async Task Original_whose_bytes_do_not_match_the_recorded_hash_is_not_sealed()
    {
        var request = NewCompletedRequest(documents: 1);
        var storage = new FakeStorage();
        storage.Files[request.Documents[0].OriginalFileId] = [9, 9, 9];
        var sealer = new FakeSealer();

        await SealAsync(request, storage, sealer, new CapturingBus(), attempts: 1);

        Assert.Empty(sealer.Requests);
        Assert.Null(request.Documents[0].SealedFileId);
    }

    [Fact]
    public async Task Hash_mismatch_is_a_permanent_failure_with_its_own_code()
    {
        var request = NewCompletedRequest(documents: 1);
        var storage = new FakeStorage();
        storage.Files[request.Documents[0].OriginalFileId] = [9, 9, 9];
        var bus = new CapturingBus();

        await SealAsync(request, storage, new FakeSealer(), bus, attempts: 1);

        var failed = Assert.Single(bus.Messages.OfType<SignatureRequestSealingFailedIntegrationEvent>());
        Assert.Equal("Signature.Sealing.OriginalHashMismatch", failed.ErrorCode);
        Assert.NotNull(request.SealingFailedAtUtc);
    }

    [Fact]
    public async Task Each_document_is_sealed_with_its_own_mode()
    {
        var request = NewCompletedRequest(documents: 2, titles: ["Engagement letter", "Form 8879 Smith"]);
        var sealer = new FakeSealer();

        await SealAsync(request, new FakeStorage(), sealer, new CapturingBus(), attempts: 1);

        Assert.Equal([FooterMode.Compact, FooterMode.None], sealer.Requests.Select(sealing => sealing.FooterMode));
    }

    [Fact]
    public async Task Request_category_does_not_change_the_mode()
    {
        // La categoría es «Fiscal» en ambos documentos y aun así cada uno sigue su propia pista.
        var request = NewCompletedRequest(documents: 2, titles: ["Form 1040 review copy", "Cover letter"]);
        var sealer = new FakeSealer();

        await SealAsync(request, new FakeStorage(), sealer, new CapturingBus(), attempts: 1);

        Assert.Equal("Fiscal", request.Category);
        Assert.Equal([FooterMode.None, FooterMode.Compact], sealer.Requests.Select(sealing => sealing.FooterMode));
    }

    [Fact]
    public async Task Timestamp_outage_is_retried()
    {
        var request = NewCompletedRequest(documents: 1);
        var sealer = new FakeSealer
        {
            FailOnCall = 1,
            Failure = new TimestampUnavailableException("TSA HTTP status 503."),
        };
        var bus = new CapturingBus();

        await Assert.ThrowsAsync<SealingTransientException>(() =>
            SealAsync(request, new FakeStorage(), sealer, bus, attempts: 1)
        );

        Assert.Empty(bus.Messages.OfType<SignatureRequestSealingFailedIntegrationEvent>());
        Assert.False(Assert.Single(sealer.Requests).AllowSealWithoutTimestamp);
    }

    [Fact]
    public async Task After_the_last_attempt_the_document_is_sealed_at_B_B_and_the_level_is_recorded()
    {
        var request = NewCompletedRequest(documents: 1);
        var sealer = new FakeSealer { Level = SealLevel.BaselineB };
        var bus = new CapturingBus();

        await SealAsync(request, new FakeStorage(), sealer, bus, attempts: SealingTransientException.FinalAttempt);

        Assert.True(Assert.Single(sealer.Requests).AllowSealWithoutTimestamp);
        Assert.Equal(SealLevel.BaselineB, request.Documents[0].SealLevel);
        Assert.Empty(bus.Messages.OfType<SignatureRequestSealingFailedIntegrationEvent>());
    }

    [Fact]
    public async Task Certificate_shows_the_office_verification_page_and_the_public_request_id()
    {
        var request = NewCompletedRequest(documents: 1, generateCertificate: true);
        var renderer = new FixedCertificateRenderer();
        var branding = TenantBrandingRef.Create(request.TenantId, DateTime.UtcNow);
        branding.SetSubDomain("manfer", DateTime.UtcNow);
        var builder = new SealingCertificateBuilder(
            renderer,
            new FakeSealer(),
            new FakeStorage(),
            new OneBranding(branding),
            NullLogger<SignatureRequest>.Instance,
            new VerifyPlatform()
        );

        await builder.GenerateAndStageAsync(request, new SealingRun(), CancellationToken.None);

        var model = Assert.Single(renderer.Models);
        Assert.Equal("https://manfer.taxoffix.io/verify", model.VerificationUrl);
        Assert.Equal(request.PublicReference!.Value, model.RequestReference);
    }

    private sealed class VerifyPlatform : IPlatformSettings
    {
        public PlatformSettingsSnapshot Current { get; } =
            new(
                1,
                "TaxOffix",
                "TaxOffix LLC",
                "taxoffix.io",
                "api.taxoffix.io",
                "support@taxoffix.io",
                "billing@taxoffix.io"
            );
    }

    private sealed class OneBranding(TenantBrandingRef branding) : ITenantBrandingRefRepository
    {
        public Task<TenantBrandingRef?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<TenantBrandingRef?>(tenantId == branding.TenantId ? branding : null);

        public Task AddAsync(TenantBrandingRef item, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<TenantBrandingRef>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TenantBrandingRef>>([branding]);

        public Task<TenantLogoRef?> GetLogoAsync(
            Guid tenantId,
            TenantLogoSurface surface,
            CancellationToken ct = default
        ) => Task.FromResult<TenantLogoRef?>(null);

        public Task<IReadOnlyList<TenantLogoRef>> ListLogosAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TenantLogoRef>>([]);

        public Task AddLogoAsync(TenantLogoRef logo, CancellationToken ct = default) => Task.CompletedTask;
    }
}
