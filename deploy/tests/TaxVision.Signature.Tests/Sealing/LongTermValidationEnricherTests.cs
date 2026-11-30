using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using TaxVision.Signature.Infrastructure.Sealing.Pades;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// B-LT cuando aplica: el DSS se añade por actualización incremental sin romper el catálogo ni la firma, solo con un
/// certificado de una CA y con datos de revocación; un certificado autofirmado se queda en B-T.
/// </summary>
public sealed class LongTermValidationEnricherTests
{
    private const string CrlUrl = "http://crl.test/ca.crl";

    [Fact]
    public async Task Enriched_pdf_keeps_its_pages_and_can_be_reopened()
    {
        using var seal = new ThrowawaySealer();
        var signed = seal.Sealer.Sign(BlankPdf()).SignedPdfBytes;

        var enriched = await Enricher(new RevocationServer(null))
            .EnrichAsync(signed, seal.CmsSigner.Chain, CancellationToken.None);

        using var pdf = PdfReader.Open(new MemoryStream(enriched.Value.Pdf), PdfDocumentOpenMode.Import);
        Assert.Equal(1, pdf.PageCount);
        Assert.True(pdf.Internals.Catalog.Elements.ContainsKey("/DSS"));
        Assert.True(pdf.Internals.Catalog.Elements.ContainsKey("/AcroForm"));
        var inspector = new SignedPdfInspector(enriched.Value.Pdf);
        Assert.True(inspector.VerifiesOver(inspector.SignedBytes, seal.CertificateDer));
    }

    [Fact]
    public void Self_issued_certificate_is_not_enriched()
    {
        var crls = new RevocationServer(null);
        using var seal = new ThrowawaySealer(Tsa(), Enricher(crls));

        var result = seal.Sealer.Sign(BlankPdf());

        Assert.True(result.HasTimestamp);
        Assert.False(result.HasLongTermValidation);
        Assert.DoesNotContain("/DSS", Encoding.Latin1.GetString(result.SignedPdfBytes));
        Assert.Equal(0, crls.Calls);
    }

    [Fact]
    public void Certificate_from_a_ca_with_revocation_data_is_sealed_at_B_LT()
    {
        var crls = new RevocationServer(null);
        using var seal = new ThrowawaySealer(Tsa(), Enricher(crls), CrlUrl);
        crls.Crl = seal.Crl;

        var result = seal.Sealer.Sign(BlankPdf());

        Assert.False(seal.CmsSigner.IsSelfIssued);
        Assert.Equal(2, seal.CmsSigner.Chain.Count);
        Assert.True(result.HasLongTermValidation);
        using var pdf = PdfReader.Open(new MemoryStream(result.SignedPdfBytes), PdfDocumentOpenMode.Import);
        Assert.True(pdf.Internals.Catalog.Elements.ContainsKey("/DSS"));
        var inspector = new SignedPdfInspector(result.SignedPdfBytes);
        Assert.True(inspector.VerifiesOver(inspector.SignedBytes, seal.CertificateDer));
    }

    [Fact]
    public void Certificate_from_a_ca_without_revocation_data_stays_at_B_T()
    {
        using var seal = new ThrowawaySealer(Tsa(), Enricher(new RevocationServer(null)), CrlUrl);

        var result = seal.Sealer.Sign(BlankPdf());

        Assert.True(result.HasTimestamp);
        Assert.False(result.HasLongTermValidation);
    }

    // ------------------------------------------------------------------

    private static FreeTsaClient Tsa() =>
        new(
            new TestTimestampAuthority().Client(),
            Options.Create(new TsaClientOptions { Endpoint = "https://tsa.test/tsr" }),
            NullLogger<FreeTsaClient>.Instance
        );

    private static LongTermValidationEnricher Enricher(RevocationServer server)
    {
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        return new LongTermValidationEnricher(
            new CrlFetcher(new HttpClient(server), cache, NullLogger<CrlFetcher>.Instance),
            new OcspFetcher(new HttpClient(server), cache, NullLogger<OcspFetcher>.Instance),
            NullLogger<LongTermValidationEnricher>.Instance
        );
    }

    private static byte[] BlankPdf()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    // Servidor de CRL de prueba: la devuelve si la tiene; sin ella, 404 como un servidor caído.
    private sealed class RevocationServer(byte[]? crl) : HttpMessageHandler
    {
        public byte[]? Crl { get; set; } = crl;

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(
                Crl is not null && request.RequestUri?.ToString() == CrlUrl
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Crl) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound)
            );
        }
    }
}
