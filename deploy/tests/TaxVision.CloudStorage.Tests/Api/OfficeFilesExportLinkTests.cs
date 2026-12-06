using System.IO.Compression;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Exports;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Tests.Application;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>
/// ZIP grande de la oficina sin pasar por la memoria del navegador: el TenantAdmin pide un enlace de un solo uso y vida
/// corta, y el navegador lo abre directo. La URL solo lleva un token opaco; Redis guarda su hash.
/// </summary>
public sealed class OfficeFilesExportLinkTests
{
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryLinkStore _links = new();
    private readonly FakeStorageAuditRepository _audit = new();
    private readonly FakeObjectStorage _storage = new() { DownloadContent = Encoding.UTF8.GetBytes("pdf") };
    private readonly FakeMessageBus _bus = new();
    private readonly CloudStorageOptions _options = new();

    public OfficeFilesExportLinkTests() =>
        _bus.OnInvokeWithResult = async message =>
            message switch
            {
                IssueOfficeFilesExportLinkCommand issue => await IssueOfficeFilesExportLinkHandler.Handle(
                    issue,
                    _links,
                    _audit,
                    new FakeSystemClock(Now),
                    new FakeUnitOfWork(),
                    CancellationToken.None
                ),
                PrepareOfficeFilesExportQuery prepare => await PrepareOfficeFilesExportHandler.Handle(
                    prepare,
                    new OneFileReader(),
                    _audit,
                    new FakeSystemClock(Now),
                    new FakeUnitOfWork(),
                    CancellationToken.None
                ),
                _ => throw new InvalidOperationException(message.GetType().Name),
            };

    [Fact]
    public async Task Issues_a_single_use_short_lived_link()
    {
        var result = await IssueOfficeFilesExportLinkHandler.Handle(
            Issue(),
            _links,
            _audit,
            new FakeSystemClock(Now),
            new FakeUnitOfWork(),
            CancellationToken.None
        );
        Assert.True(result.IsSuccess);
        var link = result.Value;

        Assert.StartsWith(OfficeFilesExportLinks.DownloadPathPrefix, link.Url);
        Assert.DoesNotContain('?', link.Url);
        Assert.Equal(Now + OfficeFilesExportLinks.Lifetime, link.ExpiresAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(5), OfficeFilesExportLinks.Lifetime);

        // Redis guarda el hash, nunca el token.
        var token = link.Url[OfficeFilesExportLinks.DownloadPathPrefix.Length..];
        Assert.True(token.Length >= 43);
        var (key, lifetime) = Assert.Single(_links.Saved);
        Assert.Equal(OfficeFilesExportLinks.Hash(token), key);
        Assert.NotEqual(token, key);
        Assert.Equal(OfficeFilesExportLinks.Lifetime, lifetime);

        // Auditado sin el token.
        var log = Assert.Single(_audit.Logs);
        Assert.Equal(IssueOfficeFilesExportLinkHandler.AuditAction, log.Action);
        Assert.DoesNotContain(token, log.Details ?? string.Empty);

        var first = await _links.RedeemAsync(key, CancellationToken.None);
        Assert.Equal(Office, first?.TenantId);
        Assert.Null(await _links.RedeemAsync(key, CancellationToken.None));
    }

    [Fact]
    public void Ticket_keeps_the_admin_scope()
    {
        var customer = Guid.NewGuid();
        var scope = new StorageActorScope(false, null)
        {
            TenantId = Office,
            BypassAssignmentFilter = false,
            AssignedCustomerIds = [customer],
            ReadableSurfaces = new HashSet<FileReadSurface> { FileReadSurface.Billing },
            HidesOwnerMediated = true,
        };

        var back = OfficeFilesExportTicket.From(Office, Admin, scope).ToScope();

        Assert.False(back.IsCustomerPortal);
        Assert.Equal(Office, back.TenantId);
        Assert.False(back.BypassAssignmentFilter);
        Assert.Equal([customer], back.AssignedCustomerIds);
        Assert.Equal([FileReadSurface.Billing], back.ReadableSurfaces!);
        Assert.True(back.HidesOwnerMediated);
    }

    [Fact]
    public async Task Link_delivery_returns_url_and_expiry()
    {
        var result = await ExportsController().OfficeFiles("link", CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var link = Assert.IsType<OfficeFilesExportLink>(ok.Value);
        Assert.StartsWith(OfficeFilesExportLinks.DownloadPathPrefix, link.Url);
        Assert.Single(_links.Saved);
    }

    [Fact]
    public async Task Unknown_delivery_is_rejected()
    {
        var result = await ExportsController().OfficeFiles("email", CancellationToken.None);

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        Assert.Empty(_links.Saved);
    }

    [Fact]
    public void Download_route_is_anonymous_and_rate_limited()
    {
        var type = typeof(OfficeExportDownloadController);
        var action = type.GetMethod(nameof(OfficeExportDownloadController.Download))!;

        Assert.NotNull(type.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Null(type.GetCustomAttribute<AuthorizeAttribute>());
        Assert.Equal("storage/exports/office-files/download", type.GetCustomAttribute<RouteAttribute>()?.Template);
        Assert.Equal("{token}", action.GetCustomAttribute<HttpGetAttribute>()?.Template);
        Assert.Equal(
            OfficeExportDownloadController.RateLimitPolicy,
            (
                action.GetCustomAttribute<EnableRateLimitingAttribute>()
                ?? type.GetCustomAttribute<EnableRateLimitingAttribute>()
            )?.PolicyName
        );
        Assert.NotNull(action.GetCustomAttribute<RateLimitExemptAttribute>());
    }

    [Fact]
    public async Task Unknown_used_or_malformed_token_returns_404()
    {
        var controller = DownloadController(out _);

        Assert.IsType<NotFoundResult>(await controller.Download(new string('a', 43), CancellationToken.None));
        Assert.IsType<NotFoundResult>(await controller.Download("../etc/passwd", CancellationToken.None));
        Assert.Equal(1, _links.Redeemed);
    }

    [Fact]
    public async Task Download_streams_the_zip_once()
    {
        var issued = await ExportsController().OfficeFiles("link", CancellationToken.None);
        var token = ((OfficeFilesExportLink)((OkObjectResult)issued).Value!).Url[
            OfficeFilesExportLinks.DownloadPathPrefix.Length..
        ];
        _storage.Existing.Add((_options.MainBucket, "tenants/x/a.pdf"));

        var controller = DownloadController(out var body);
        var result = await controller.Download(token, CancellationToken.None);

        Assert.IsType<EmptyResult>(result);
        var response = controller.ControllerContext.HttpContext.Response;
        Assert.Equal("application/zip", response.ContentType);
        Assert.Equal("no-store", response.Headers.CacheControl.ToString());
        body.Position = 0;
        using (var zip = new ZipArchive(body, ZipArchiveMode.Read))
            Assert.Contains(zip.Entries, entry => entry.FullName == "Unfiled/documents/a.pdf");
        Assert.Contains(_audit.Logs, log => log.Action == PrepareOfficeFilesExportHandler.AuditAction);

        // Segundo uso del mismo enlace: no existe.
        Assert.IsType<NotFoundResult>(await DownloadController(out _).Download(token, CancellationToken.None));
    }

    private IssueOfficeFilesExportLinkCommand Issue() =>
        new(
            Office,
            Admin,
            new StorageActorScope(false, null) { TenantId = Office },
            new RequestAuditContext("10.0.0.1", "test", "corr-link")
        );

    private OfficeExportsController ExportsController()
    {
        var correlation = new CorrelationContext();
        correlation.Set("corr-link");
        return new OfficeExportsController(
            _bus,
            correlation,
            _storage,
            Options.Create(_options),
            new PassThroughResolver(),
            NullLogger<OfficeExportsController>.Instance
        )
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [
                                new Claim("tenant_id", Office.ToString()),
                                new Claim("sub", Admin.ToString()),
                                new Claim("actor_type", "TenantAdmin"),
                            ],
                            "test"
                        )
                    ),
                },
            },
        };
    }

    private OfficeExportDownloadController DownloadController(out MemoryStream body)
    {
        var correlation = new CorrelationContext();
        correlation.Set("corr-download");
        body = new MemoryStream();
        var context = new DefaultHttpContext();
        context.Response.Body = body;
        return new OfficeExportDownloadController(
            _bus,
            correlation,
            _links,
            _storage,
            Options.Create(_options),
            NullLogger<OfficeExportDownloadController>.Instance
        )
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };
    }

    private sealed class InMemoryLinkStore : IOfficeFilesExportLinkStore
    {
        private readonly Dictionary<string, OfficeFilesExportTicket> _tickets = new(StringComparer.Ordinal);

        public List<(string Key, TimeSpan Lifetime)> Saved { get; } = [];
        public int Redeemed { get; private set; }

        public Task SaveAsync(string tokenHash, OfficeFilesExportTicket ticket, TimeSpan lifetime, CancellationToken ct)
        {
            Saved.Add((tokenHash, lifetime));
            _tickets[tokenHash] = ticket;
            return Task.CompletedTask;
        }

        public Task<OfficeFilesExportTicket?> RedeemAsync(string tokenHash, CancellationToken ct)
        {
            Redeemed++;
            return Task.FromResult(_tickets.Remove(tokenHash, out var ticket) ? ticket : null);
        }
    }

    private sealed class PassThroughResolver : IStorageActorScopeResolver
    {
        public Task<StorageActorScope> ResolveAsync(
            ClaimsPrincipal user,
            Guid tenantId,
            Guid actorId,
            StorageActorScope baseScope,
            CancellationToken ct
        ) => Task.FromResult(baseScope with { TenantId = tenantId });
    }

    private sealed class OneFileReader : IOfficeFilesExportReader
    {
        public Task<IReadOnlyList<OfficeExportFile>> ListAvailableFilesAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OfficeExportFile>>([
                new(
                    Guid.NewGuid(),
                    null,
                    OwnerType.Tenant,
                    null,
                    FolderType.Documents,
                    null,
                    "tenants/x/a.pdf",
                    "a.pdf",
                    3,
                    null,
                    Now
                ),
            ]);

        public Task<IReadOnlyList<OfficeExportFolder>> ListFoldersAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OfficeExportFolder>>([]);
    }
}
