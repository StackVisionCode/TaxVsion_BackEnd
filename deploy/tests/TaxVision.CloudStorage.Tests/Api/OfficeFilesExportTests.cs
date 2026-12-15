using System.IO.Compression;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Persistence;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Exports;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Tests.Application;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>
/// ZIP con todos los archivos de la oficina (V2-F5-L12): solo el TenantAdmin, nunca el operador, también con el token
/// de solo exportación. Fuera lo privado de cada miembro (chats, llamadas, notas y buzones personales).
/// </summary>
public sealed class OfficeFilesExportTests
{
    private static readonly MethodInfo Action = typeof(OfficeExportsController).GetMethod(
        nameof(OfficeExportsController.OfficeFiles)
    )!;

    private static readonly Guid Office = Guid.NewGuid();
    private static readonly DateTime UploadedAt = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    [Fact]
    public async Task Zips_only_the_office_files()
    {
        var clientFolder = Guid.NewGuid();
        var reader = new InMemoryReader(
            [
                File("w2.pdf", folder: clientFolder),
                File("w2.PDF", folder: clientFolder),
                File("a:b?.pdf"),
                File("statement.pdf", owner: OwnerType.Customer, folderType: FolderType.EmailOutgoing),
                File("car.jpg", owner: OwnerType.Customer, folderType: FolderType.VehiclePhotos),
                File("manifest.csv"),
                // Privado de cada miembro: lo entrega su dueño, no la oficina.
                File("chat.png", owner: OwnerType.Communication, folderType: FolderType.Other),
                File("voice.webm", owner: OwnerType.Communication, folderType: FolderType.VoiceNotes),
                File("call.mp4", owner: OwnerType.Communication, folderType: FolderType.Recordings),
                File("note.pdf", source: FileReadGate.NoteResourceType),
                File("inbox.pdf", owner: OwnerType.User, folderType: FolderType.EmailIncoming),
                File("sent.pdf", owner: OwnerType.User, folderType: FolderType.EmailOutgoing),
            ],
            [new OfficeExportFolder(clientFolder, "/Clients/Ana: Smith/Taxes 2025")]
        );
        var audit = new FakeStorageAuditRepository();

        var plan = await PrepareOfficeFilesExportHandler.Handle(
            new PrepareOfficeFilesExportQuery(
                Office,
                Guid.NewGuid(),
                new StorageActorScope(false, null) { TenantId = Office, HidesOwnerMediated = true },
                new RequestAuditContext("10.0.0.1", "test", "corr-1")
            ),
            reader,
            audit,
            new FixedClock(UploadedAt),
            new NoUnitOfWork(),
            CancellationToken.None
        );

        Assert.True(plan.IsSuccess);
        Assert.Equal(Office, reader.AskedTenant);
        Assert.Equal(
            [
                "Clients/Ana_ Smith/Taxes 2025/w2.pdf",
                "Clients/Ana_ Smith/Taxes 2025/w2_1.PDF",
                "Unfiled/documents/a_b_.pdf",
                "Unfiled/email-outgoing/statement.pdf",
                "Unfiled/vehicle-photos/car.jpg",
                "Unfiled/documents/manifest.csv",
            ],
            plan.Value.Entries.Select(entry => entry.EntryName)
        );
        var log = Assert.Single(audit.Logs);
        Assert.Equal(PrepareOfficeFilesExportHandler.AuditAction, log.Action);
        Assert.Equal("files=6;bytes=600", log.Details);
    }

    [Fact]
    public async Task Includes_manifest()
    {
        var storage = new FakeObjectStorage { DownloadContent = Encoding.UTF8.GetBytes("pdf-bytes") };
        storage.Existing.Add(("main", "tenants/x/a.pdf"));
        OfficeFilesExportEntry[] entries =
        [
            new(Guid.NewGuid(), "tenants/x/a.pdf", "Clients/a.pdf", 9, UploadedAt, new string('a', 64)),
            new(Guid.NewGuid(), "tenants/x/gone.pdf", "=gone.pdf", 4, UploadedAt, null),
        ];

        using var body = new MemoryStream();
        await OfficeFilesZip.WriteAsync(body, entries, storage, "main", NullLogger.Instance, CancellationToken.None);

        body.Position = 0;
        using var zip = new ZipArchive(body, ZipArchiveMode.Read);
        Assert.Equal(["Clients/a.pdf", OfficeFilesExportLayout.ManifestName], zip.Entries.Select(e => e.FullName));
        using var reader = new StreamReader(zip.GetEntry(OfficeFilesExportLayout.ManifestName)!.Open());
        var manifest = (await reader.ReadToEndAsync())
            .TrimStart('﻿')
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("path,size_bytes,uploaded_at_utc,sha256,status", manifest[0]);
        Assert.Equal($"Clients/a.pdf,9,2026-03-04T05:06:07Z,{new string('a', 64)},included", manifest[1]);
        // El que falta en el almacén queda en el manifiesto sin cortar el ZIP; la ruta no se abre como fórmula.
        Assert.Equal("'=gone.pdf,4,2026-03-04T05:06:07Z,,unavailable", manifest[2]);
    }

    [Fact]
    public void Rejects_non_admin()
    {
        Assert.Contains(
            typeof(OfficeExportsController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.GetType() == typeof(AuthorizeAttribute)
        );
        Assert.Equal([ActorType.TenantAdmin], ActorTypes());
        Assert.Equal([CloudStoragePermissions.OfficeExport], Permissions());
        Assert.Equal("cloudstorage.i.office_export", Action.GetCustomAttribute<RateLimitAttribute>()?.PolicyName);

        var deny = Attribute<DenyPlatformAdminAttribute>();
        Assert.NotNull(deny);
        var operatorContext = Context(Claims("PlatformAdmin"));
        deny.OnAuthorization(operatorContext);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(operatorContext.Result).StatusCode);
        var adminContext = Context(Claims("TenantAdmin"));
        deny.OnAuthorization(adminContext);
        Assert.Null(adminContext.Result);
    }

    [Fact]
    public async Task Allowed_with_export_only_mark()
    {
        Assert.Contains(("POST", "/storage/exports/office-files"), ClosedTenantExportAccess.AllowedRoutes);
        Assert.True(ClosedTenantExportAccess.IsAllowed("POST", "/storage/exports/office-files"));
        Assert.Contains(
            ("POST", "/storage/exports/office-files"),
            ClosedTenantExportRoutes.Declared(typeof(OfficeExportsController).Assembly)
        );

        var user = Claims(
            "TenantAdmin",
            new Claim(ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly),
            new Claim(ClosedTenantExportAccess.ReleaseClaimType, ClosedTenantExportAccess.Released)
        );
        var http = new DefaultHttpContext { User = user };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(Metadata()), Action.Name));

        // Oficina cerrada: sin módulos, pero la acción de exportación pasa el gate y el filtro.
        Assert.True(
            await new ClosedTenantExportModuleSource(
                new NoModules(),
                new HttpContextAccessor { HttpContext = http }
            ).IsModuleEnabledAsync(user, "documents")
        );
        var context = Context(user, Metadata());
        new ClosedTenantExportFilter().OnAuthorization(context);
        Assert.Null(context.Result);
    }

    private static OfficeExportFile File(
        string name,
        Guid? folder = null,
        OwnerType owner = OwnerType.Tenant,
        FolderType folderType = FolderType.Documents,
        string? source = null
    ) =>
        new(
            Guid.NewGuid(),
            folder,
            owner,
            owner == OwnerType.Tenant ? null : Guid.NewGuid(),
            folderType,
            source,
            $"tenants/{Office:N}/{Guid.NewGuid():N}",
            name,
            100,
            null,
            UploadedAt
        );

    private static object[] Metadata() =>
        [.. typeof(OfficeExportsController).GetCustomAttributes(true), .. Action.GetCustomAttributes(true)];

    private static T? Attribute<T>()
        where T : Attribute =>
        Action.GetCustomAttribute<T>(inherit: true)
        ?? typeof(OfficeExportsController).GetCustomAttribute<T>(inherit: true);

    private static string[] Permissions() =>
        typeof(OfficeExportsController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(Action.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private static ActorType[] ActorTypes() =>
        (
            Action.GetCustomAttribute<AllowActorTypesAttribute>()
            ?? typeof(OfficeExportsController).GetCustomAttribute<AllowActorTypesAttribute>()
        )!.ActorTypes.ToArray();

    private static ClaimsPrincipal Claims(string actorType, params Claim[] extra) =>
        new(
            new ClaimsIdentity(
                [new Claim("actor_type", actorType), new Claim(ClaimTypes.Role, actorType), .. extra],
                "Bearer"
            )
        );

    private static AuthorizationFilterContext Context(ClaimsPrincipal user, object[]? metadata = null) =>
        new(
            new ActionContext(
                new DefaultHttpContext { User = user },
                new RouteData(),
                new ActionDescriptor { EndpointMetadata = metadata ?? [] }
            ),
            []
        );

    private sealed class InMemoryReader(
        IReadOnlyList<OfficeExportFile> files,
        IReadOnlyList<OfficeExportFolder> folders
    ) : IOfficeFilesExportReader
    {
        public Guid AskedTenant { get; private set; }

        public Task<IReadOnlyList<OfficeExportFile>> ListAvailableFilesAsync(Guid tenantId, CancellationToken ct)
        {
            AskedTenant = tenantId;
            return Task.FromResult(files);
        }

        public Task<IReadOnlyList<OfficeExportFolder>> ListFoldersAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(folders);
    }

    private sealed class FixedClock(DateTime now) : ISystemClock
    {
        public DateTime UtcNow => now;
    }

    private sealed class NoUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class NoModules : ITenantModuleEntitlementsSource
    {
        public Task<bool> IsModuleEnabledAsync(ClaimsPrincipal user, string module, CancellationToken ct = default) =>
            Task.FromResult(false);
    }
}
