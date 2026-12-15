using System.IdentityModel.Tokens.Jwt;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Exports;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Tests.Application;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// Host real contra la base temporal (el almacén de objetos es un doble): <c>POST /storage/exports/office-files</c>
/// devuelve en un ZIP los archivos disponibles de la oficina, con su ruta de carpetas y <c>manifest.csv</c>; nada de
/// otra oficina, de la plataforma, de la papelera ni lo privado de cada miembro.
/// </summary>
public sealed class OfficeFilesExportTests : IClassFixture<CloudStorageApiFactory>, IAsyncLifetime
{
    private const string Route = "/storage/exports/office-files";
    private static readonly ChecksumSha256 Checksum = ChecksumSha256.Create(new string('b', 64)).Value;

    private readonly CloudStorageApiFactory _baseFactory;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeObjectStorage _storage = new() { DownloadContent = Encoding.UTF8.GetBytes("bytes") };
    private readonly Dictionary<Guid, string[]> _grants = [];
    private readonly Guid _office = Guid.NewGuid();
    private readonly Guid _otherOffice = Guid.NewGuid();
    private readonly Guid _folder = Guid.NewGuid();
    private readonly DateTime _createdAt = DateTime.UtcNow.AddHours(-2);
    private bool _closed;

    public OfficeFilesExportTests(CloudStorageApiFactory factory)
    {
        _baseFactory = factory;
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", CloudStorageIntegrationDatabase.ConnectionString);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IObjectStorage>(_storage);
                services.AddSingleton<IUserPermissionsSource>(new GrantedPermissions(_grants));
                // Oficina cerrada = ningún módulo; la excepción de solo exportación decora la fuente como en Program.
                services.AddSingleton<ITenantModuleEntitlementsSource>(provider => new ClosedTenantExportModuleSource(
                    new Modules(() => !_closed),
                    provider.GetRequiredService<IHttpContextAccessor>()
                ));
            });
        });
    }

    public async Task InitializeAsync()
    {
        await using var db = NewContext(_office);
        var folder = Folder
            .Create(
                _folder,
                _office,
                OwnerType.Tenant,
                null,
                null,
                FolderName.Create("Clients").Value,
                null,
                Guid.NewGuid(),
                _createdAt
            )
            .Value;
        db.Folders.Add(folder);

        var inFolder = Available(_office, OwnerType.Tenant, null, FolderType.Documents, "w2.pdf");
        inFolder.MoveToFolder(_folder, _createdAt);
        var trashed = Available(_office, OwnerType.Tenant, null, FolderType.Documents, "trashed.pdf");
        trashed.SoftDelete(_createdAt, TimeSpan.FromDays(30));
        var infected = Registered(_office, OwnerType.Tenant, null, FolderType.Documents, "virus.pdf");
        infected.MarkPendingScan(_createdAt);
        infected.MarkScanning();
        infected.MarkInfected("EICAR", "application/pdf", _createdAt);

        db.Files.AddRange(
            inFolder,
            Available(_office, OwnerType.Customer, Guid.NewGuid(), FolderType.Documents, "id.pdf"),
            Available(_office, OwnerType.Communication, Guid.NewGuid(), FolderType.Other, "chat.png"),
            trashed,
            infected,
            Available(_otherOffice, OwnerType.Tenant, null, FolderType.Documents, "other-office.pdf"),
            Available(PlatformTenant.Id, OwnerType.Tenant, null, FolderType.Templates, "platform.html")
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext(_office);
        var marker = _office.ToString("N");
        await db.Files.IgnoreQueryFilters().Where(f => f.ObjectKey.Contains(marker)).ExecuteDeleteAsync();
        await db.Folders.IgnoreQueryFilters().Where(f => f.TenantId == _office).ExecuteDeleteAsync();
        await db.AccessLogs.IgnoreQueryFilters().Where(l => l.TenantId == _office).ExecuteDeleteAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Zips_only_the_office_files()
    {
        var response = await Admin().PostAsync(Route, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        var entries = await EntriesAsync(response);
        Assert.Equal(
            ["Clients/w2.pdf", "Unfiled/documents/id.pdf", OfficeFilesExportLayout.ManifestName],
            entries.Keys.Order(StringComparer.Ordinal)
        );
        Assert.Equal("bytes", entries["Clients/w2.pdf"]);

        await using var db = NewContext(_office);
        var log = await db.AccessLogs.IgnoreQueryFilters().SingleAsync(l => l.TenantId == _office);
        Assert.Equal(PrepareOfficeFilesExportHandler.AuditAction, log.Action);
        Assert.Equal("files=2;bytes=200", log.Details);
    }

    [Fact]
    public async Task Includes_manifest()
    {
        var entries = await EntriesAsync(await Admin().PostAsync(Route, null));

        var rows = entries[OfficeFilesExportLayout.ManifestName]
            .TrimStart('﻿')
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("path,size_bytes,uploaded_at_utc,sha256,status", rows[0]);
        Assert.Equal(2, rows.Length - 1);
        Assert.Contains(rows, row => row.StartsWith("Clients/w2.pdf,100,", StringComparison.Ordinal));
        Assert.All(rows.Skip(1), row => Assert.EndsWith($",{new string('b', 64)},included", row));
    }

    [Fact]
    public async Task Rejects_non_admin()
    {
        var employee = await Client("TenantEmployee", [CloudStoragePermissions.OfficeExport]).PostAsync(Route, null);
        var operatorToken = await Client("PlatformAdmin", [CloudStoragePermissions.OfficeExport])
            .PostAsync(Route, null);
        var adminWithoutPermission = await Client("TenantAdmin", []).PostAsync(Route, null);

        Assert.Equal(HttpStatusCode.Forbidden, employee.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, operatorToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, adminWithoutPermission.StatusCode);
    }

    [Fact]
    public async Task Allowed_with_export_only_mark()
    {
        _closed = true;
        var client = Client(
            "TenantAdmin",
            [CloudStoragePermissions.OfficeExport, CustomersPermissions.ViewAll, CloudStoragePermissions.FileView],
            new Claim(ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly),
            new Claim(ClosedTenantExportAccess.ReleaseClaimType, ClosedTenantExportAccess.Released)
        );

        var export = await client.PostAsync(Route, null);
        var other = await client.GetAsync("/storage/files");

        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Contains("Clients/w2.pdf", (await EntriesAsync(export)).Keys);
        // Otra ruta con la misma marca: sin módulos la corta ya el gate (el Gateway responde Tenant.ExportOnly antes).
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
    }

    [Fact]
    public async Task Link_downloads_the_zip_once_without_a_session()
    {
        var issued = await Admin().PostAsync($"{Route}?delivery=link", null);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var link = await issued.Content.ReadFromJsonAsync<OfficeFilesExportLink>();
        Assert.NotNull(link);
        Assert.StartsWith(OfficeFilesExportLinks.DownloadPathPrefix, link.Url);

        // Sin sesión: el navegador abre la ruta tal cual.
        var anonymous = _factory.CreateClient();
        var download = await anonymous.GetAsync(link.Url);
        Assert.Equal("no-store", download.Headers.CacheControl?.ToString());
        Assert.Contains("Clients/w2.pdf", (await EntriesAsync(download)).Keys);

        var again = await anonymous.GetAsync(link.Url);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    private HttpClient Admin() =>
        Client(
            "TenantAdmin",
            [
                CloudStoragePermissions.OfficeExport,
                CustomersPermissions.ViewAll,
                "invoicing.view",
                SignaturePermissions.RequestRead,
            ]
        );

    private HttpClient Client(string actorType, string[] permissions, params Claim[] extra)
    {
        var user = Guid.NewGuid();
        _grants[user] = permissions;
        var claims = new List<Claim>
        {
            new("sub", user.ToString()),
            new("tenant_id", _office.ToString()),
            new("actor_type", actorType),
        };
        if (actorType == "PlatformAdmin")
            claims.Add(new Claim(ClaimTypes.Role, "PlatformAdmin"));
        claims.AddRange(extra);

        var token = new JwtSecurityToken(
            issuer: _baseFactory.JwtIssuer,
            audience: _baseFactory.JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_baseFactory.JwtSecret)),
                SecurityAlgorithms.HmacSha256
            )
        );
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            new JwtSecurityTokenHandler().WriteToken(token)
        );
        return client;
    }

    private static async Task<Dictionary<string, string>> EntriesAsync(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            entries[entry.FullName] = await reader.ReadToEndAsync();
        }
        return entries;
    }

    private FileObject Available(Guid tenant, OwnerType owner, Guid? ownerId, FolderType folderType, string name)
    {
        var file = Registered(tenant, owner, ownerId, folderType, name);
        file.MarkPendingScan(_createdAt);
        file.MarkScanning();
        file.MarkAvailable(Checksum, "application/pdf", _createdAt);
        _storage.Existing.Add((MainBucket, file.ObjectKey));
        return file;
    }

    private FileObject Registered(Guid tenant, OwnerType owner, Guid? ownerId, FolderType folderType, string name)
    {
        var id = Guid.NewGuid();
        return FileObject
            .Register(
                id,
                tenant,
                owner,
                ownerId,
                folderType,
                folderType.RequiresYear() ? 2025 : null,
                // La clave lleva la oficina de la prueba para que la limpieza no toque nada más.
                ObjectKey.Create($"tenants/{tenant:N}/{_office:N}/{id:N}.pdf").Value,
                name,
                "application/pdf",
                100,
                Guid.NewGuid(),
                _createdAt,
                _createdAt.AddHours(1)
            )
            .Value;
    }

    private string MainBucket => _factory.Services.GetRequiredService<IOptions<CloudStorageOptions>>().Value.MainBucket;

    private static CloudStorageDbContext NewContext(Guid tenant) =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenant)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }

    private sealed class GrantedPermissions(Dictionary<Guid, string[]> grants) : IUserPermissionsSource
    {
        public Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken ct = default) =>
            Task.FromResult(
                user.TryGetUserId(out var userId)
                    && grants.TryGetValue(userId, out var granted)
                    && granted.Contains(permission)
            );
    }

    private sealed class Modules(Func<bool> enabled) : ITenantModuleEntitlementsSource
    {
        public Task<bool> IsModuleEnabledAsync(ClaimsPrincipal user, string module, CancellationToken ct = default) =>
            Task.FromResult(enabled());
    }
}
