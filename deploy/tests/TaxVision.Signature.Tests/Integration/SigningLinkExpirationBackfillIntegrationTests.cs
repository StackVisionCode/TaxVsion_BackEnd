using System.Reflection;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Scheduling;
using Wolverine.Tracking;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// SP-19 (D-98) contra el SQL Server de pruebas: el backfill solo toca las solicitudes abiertas sin
/// vencimiento de la oficina que recibe (tenant propio), avisa una vez y una segunda pasada no hace nada.
/// </summary>
public sealed class SigningLinkExpirationBackfillIntegrationTests(SignatureSchedulersApiFactory factory)
    : IClassFixture<SignatureSchedulersApiFactory>,
        IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.SignatureRequests.IgnoreQueryFilters().Where(r => r.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Open_links_without_expiration_get_one_and_the_office_is_told_once()
    {
        var legacy = await SeedSentAsync(withoutExpiration: true);
        var current = await SeedSentAsync(withoutExpiration: false);
        var currentExpiry = current.ExpiresAtUtc;
        var expiresAt = new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc);

        var first = await RunAsync(expiresAt);
        var second = await RunAsync(expiresAt.AddDays(5));

        await using var db = NewContext();
        var stored = await db.SignatureRequests.IgnoreQueryFilters().Where(r => r.TenantId == _tenantId).ToListAsync();
        var storedLegacy = stored.Single(r => r.Id == legacy.Id);
        Assert.Equal(expiresAt, storedLegacy.ExpiresAtUtc);
        Assert.True(storedLegacy.ExpirationEnabled);
        Assert.Equal(SignatureRequestStatus.InProgress, storedLegacy.Status);
        Assert.Equal(currentExpiry, stored.Single(r => r.Id == current.Id).ExpiresAtUtc);

        var notice = Assert.Single(first);
        Assert.Equal(1, notice.RequestCount);
        Assert.Equal(expiresAt, notice.ExpiresAtUtc);
        Assert.Empty(second);
    }

    private async Task<IReadOnlyList<SignatureLinksExpirationAssignedIntegrationEvent>> RunAsync(DateTime expiresAt)
    {
        var job = new SigningLinkExpirationBackfillJob(
            factory.Services,
            NullLogger<SigningLinkExpirationBackfillJob>.Instance
        );
        var session = await factory
            .Services.GetRequiredService<IHost>()
            .TrackActivity()
            .Timeout(TimeSpan.FromSeconds(60))
            .ExecuteAndWaitAsync(
                (Func<Wolverine.IMessageContext, Task>)(
                    _ => job.BackfillAsync([_tenantId], expiresAt, CancellationToken.None)
                )
            );
        return session
            .Sent.MessagesOf<SignatureLinksExpirationAssignedIntegrationEvent>()
            .Where(evt => evt.TenantId == _tenantId)
            .ToList();
    }

    private async Task<SignatureRequest> SeedSentAsync(bool withoutExpiration)
    {
        var limits = TestSignatureLimits.Default;
        var request = SignatureRequest
            .CreateDraft(limits, _tenantId, Guid.NewGuid(), "Open link", null, "Fiscal", 72, false, false, false)
            .Value;
        var document = request.AddDocument(limits, Guid.NewGuid(), "Return").Value;
        var signer = request
            .AddSigner(
                limits,
                SignerEmail.Create("s@example.test").Value,
                SignerFullName.Create("Signer One").Value,
                null
            )
            .Value;
        Assert.True(
            request
                .PlaceField(
                    TestSignatureLimits.MaxFieldsPerSigner,
                    signer.Id,
                    document.Id,
                    SignatureFieldKind.Signature,
                    FieldPosition.Create(1, 0.1, 0.1, 0.2, 0.05).Value,
                    null,
                    true
                )
                .IsSuccess
        );
        Assert.True(
            request
                .AttachVerifiedDocument(
                    document.Id,
                    VerifiedDocument.Create(DocumentHash.Create(new string('a', 64)).Value, 5).Value
                )
                .IsSuccess
        );
        Assert.True(request.Send(DateTime.UtcNow).IsSuccess);
        if (withoutExpiration)
        {
            // Como quedaron las enviadas antes de SP-19 con "never expires".
            Set(request, nameof(SignatureRequest.ExpirationEnabled), false);
            Set(request, nameof(SignatureRequest.TokenExpirationHours), null);
            Set(request, nameof(SignatureRequest.ExpiresAtUtc), null);
        }

        await using var db = NewContext();
        db.SignatureRequests.Add(request);
        await db.SaveChangesAsync();
        return request;
    }

    private static void Set(SignatureRequest request, string property, object? value) =>
        typeof(SignatureRequest)
            .GetProperty(property, BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(request, value);

    private SignatureDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<SignatureDbContext>()
                .UseSqlServer(SignatureTestDatabase.ConnectionString)
                .Options,
            new FixedTenant(_tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
