using System.IdentityModel.Tokens.Jwt;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Audit;
using TaxVision.Signature.Domain.Permissions;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Tests.Exports;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// ZIP de salida por HTTP con el host real y base temporal: dos solicitudes completadas dan dos PDF y el manifiesto,
/// la descarga queda en la cadena de auditoría de cada solicitud, y empleado y operador reciben 403. CloudStorage se
/// sustituye por un doble que entrega los bytes por id.
/// </summary>
public sealed class SignedDocumentsExportTests(SignedDocumentsExportHostFixture host)
    : IClassFixture<SignedDocumentsExportHostFixture>
{
    private static readonly DateTime At = DateTime.UtcNow.AddDays(-2);

    [Fact(Timeout = 120_000)]
    public async Task Zip_contains_sealed_pdfs_and_manifest()
    {
        var office = await host.SeedOfficeAsync(At);

        var response = await host.ExportAsync(office.TenantId, office.AdminId, "TenantAdmin", At);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        using var zip = await ReadZipAsync(response);
        var pdfs = zip.Entries.Where(entry => entry.FullName.EndsWith(".pdf", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, pdfs.Count);
        foreach (var pdf in pdfs)
        {
            using var reader = new StreamReader(pdf.Open());
            Assert.StartsWith("%PDF-", await reader.ReadToEndAsync());
        }

        var manifest = Assert.Single(zip.Entries, entry => entry.FullName == "manifest.csv");
        using var manifestReader = new StreamReader(manifest.Open(), Encoding.UTF8);
        var lines = (await manifestReader.ReadToEndAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.All(pdfs, pdf => Assert.Contains(lines, line => line.Contains(pdf.FullName, StringComparison.Ordinal)));
        Assert.All(office.References, reference => Assert.Contains(lines, line => line.StartsWith(reference)));
    }

    [Fact(Timeout = 120_000)]
    public async Task Export_is_audited()
    {
        var office = await host.SeedOfficeAsync(At);

        var response = await host.ExportAsync(office.TenantId, office.AdminId, "TenantAdmin", At);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await response.Content.ReadAsByteArrayAsync();

        await using var db = host.Database.NewContext(office.TenantId);
        var events = await db
            .SignatureAuditEvents.IgnoreQueryFilters()
            .Where(e => e.TenantId == office.TenantId && e.Kind == SignatureAuditEventKind.SignedDocumentsExported)
            .ToListAsync();
        Assert.Equal(office.RequestIds.OrderBy(id => id), events.Select(e => e.SignatureRequestId).OrderBy(id => id));
        Assert.All(
            events,
            e =>
            {
                using var payload = JsonDocument.Parse(e.PayloadJson);
                Assert.Equal(office.AdminId, payload.RootElement.GetProperty("byUserId").GetGuid());
                Assert.Equal(2, payload.RootElement.GetProperty("documentCount").GetInt32());
                Assert.True(payload.RootElement.TryGetProperty("fromUtc", out _));
                Assert.True(payload.RootElement.TryGetProperty("toUtc", out _));
            }
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Employee_and_operator_are_forbidden()
    {
        var office = await host.SeedOfficeAsync(At);

        var employee = await host.ExportAsync(office.TenantId, office.EmployeeId, "TenantEmployee", At);
        var platformOperator = await host.ExportAsync(office.TenantId, Guid.NewGuid(), "PlatformAdmin", At);

        Assert.Equal(HttpStatusCode.Forbidden, employee.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, platformOperator.StatusCode);
    }

    private static async Task<ZipArchive> ReadZipAsync(HttpResponseMessage response)
    {
        var buffer = new MemoryStream(await response.Content.ReadAsByteArrayAsync());
        return new ZipArchive(buffer, ZipArchiveMode.Read);
    }
}

public sealed record ExportOffice(
    Guid TenantId,
    Guid AdminId,
    Guid EmployeeId,
    IReadOnlyList<Guid> RequestIds,
    IReadOnlyList<string> References
);

public sealed class SignedDocumentsExportHostFixture : IAsyncLifetime
{
    private HostFactory? _factory;

    internal SignatureTemporaryDatabase Database { get; } = new();

    public async Task InitializeAsync()
    {
        await Database.CreateAsync();
        _factory = new HostFactory(Database.ConnectionString);
        _ = _factory.Server;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        await Database.DropAsync();
    }

    /// <summary>Oficina con dos solicitudes completadas y selladas, una en curso, su secreto de auditoría y permisos.</summary>
    public async Task<ExportOffice> SeedOfficeAsync(DateTime atUtc)
    {
        var tenantId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var completed = new[]
        {
            ExportTestRequests.Completed(tenantId, atUtc),
            ExportTestRequests.Completed(tenantId, atUtc),
        };

        string protectedSecret;
        using (var scope = _factory!.Services.CreateScope())
            protectedSecret = scope.ServiceProvider.GetRequiredService<IAuditSecretFactory>().GenerateProtected();

        await using var db = Database.NewContext(tenantId);
        db.TenantSignatureSettings.Add(TenantSignatureSettings.CreateForNewTenant(tenantId, protectedSecret).Value);
        db.SignatureRequests.AddRange(completed);
        db.SignatureRequests.Add(ExportTestRequests.InProgressWithSealedDocument(tenantId, atUtc));
        db.AuthzUserPermissionsProjections.Add(
            AuthzUserPermissionsProjection.Create(tenantId, adminId, 1, [SignaturePermissions.DocumentExport], [])
        );
        db.AuthzUserPermissionsProjections.Add(
            AuthzUserPermissionsProjection.Create(tenantId, employeeId, 1, [SignaturePermissions.RequestRead], [])
        );
        await db.SaveChangesAsync();

        return new ExportOffice(
            tenantId,
            adminId,
            employeeId,
            completed.Select(request => request.Id).ToList(),
            completed.Select(request => request.PublicReference!.Value).ToList()
        );
    }

    public async Task<HttpResponseMessage> ExportAsync(Guid tenantId, Guid userId, string actorType, DateTime atUtc)
    {
        var client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Mint(tenantId, userId, actorType)
        );
        return await client.PostAsJsonAsync(
            "/signature/exports/signed-documents",
            new { fromUtc = atUtc.AddDays(-1), toUtc = atUtc.AddDays(1) }
        );
    }

    private string Mint(Guid tenantId, Guid userId, string actorType)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_factory!.JwtSecret));
        var token = new JwtSecurityToken(
            issuer: _factory.JwtIssuer,
            audience: _factory.JwtAudience,
            claims:
            [
                new Claim("sub", userId.ToString()),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim("actor_type", actorType),
                new Claim(ClaimTypes.Role, actorType),
                new Claim("perm_v", "1"),
            ],
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        );
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class HostFactory(string connectionString) : SignatureApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ConnectionStrings:Default", connectionString);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISignatureCloudStorageClient>();
                services.AddSingleton<ISignatureCloudStorageClient, PdfStorage>();
            });
        }
    }

    /// <summary>Devuelve un PDF mínimo por id; el resto del contrato no se usa en la exportación.</summary>
    private sealed class PdfStorage : ISignatureCloudStorageClient
    {
        public Task<Result<byte[]>> DownloadAsync(Guid tenantId, Guid fileId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Encoding.ASCII.GetBytes($"%PDF-1.7 {fileId:N}")));

        public Task<Result<SaveFileRequestedIntegrationEvent>> StageAsync(
            Guid tenantId,
            SignatureFileUpload upload,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<Result<Uri>> GetDownloadUrlAsync(Guid tenantId, Guid fileId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Result<Guid>> CopyToCustomerAsync(
            Guid tenantId,
            Guid sourceFileId,
            Guid customerId,
            int taxYear,
            SignatureFileSource source,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<Result<SignatureFileMetadata>> GetFileAsync(
            Guid tenantId,
            Guid fileId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }
}
