using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using Wolverine.Tracking;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// PB-07. Host real de Auth sobre la base temporal (BB-10): "Delete client" deja la cuenta de portal sin datos
/// personales, sin sesiones, tokens ni MFA, y sin poder volver a entrar. La auditoría queda sin IP ni navegador.
/// La cuenta de otro cliente de la misma oficina no cambia.
/// </summary>
public sealed class AuthCustomerErasureIntegrationTests : IClassFixture<AuthApiFactory>
{
    private const string Password = "Portal-Test-Password-1!";
    private const string Phone = "+15555550123";
    private readonly AuthApiFactory _factory;
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly string _email = $"{Guid.NewGuid():N}@example.test";
    private readonly string _otherEmail = $"{Guid.NewGuid():N}@example.test";

    public AuthCustomerErasureIntegrationTests(AuthApiFactory factory) => _factory = factory;

    [Fact(Timeout = 120_000)]
    public async Task DeleteClient_ErasesThePortalAccount_AndItCannotSignInAgain()
    {
        var tenant = await SeedTenantAsync();
        var user = await SeedPortalUserAsync(tenant.Id, _customerId, _email);
        var other = await SeedPortalUserAsync(tenant.Id, _otherCustomerId, _otherEmail);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(tenant.Id, _email)).StatusCode);
        var sessionId = await SingleActiveSessionAsync(user.Id);
        await SeedSecurityRowsAsync(tenant.Id, user.Id);
        await SeedSecurityRowsAsync(tenant.Id, other.Id);

        var tracked = await DeliverAsync(Erasure(tenant.Id));

        var ack = tracked.FindSingleTrackedMessageOfType<CustomerErasureStepCompletedIntegrationEvent>();
        Assert.Equal("Auth", ack.Service);
        Assert.Equal(_customerId, ack.CustomerId);
        Assert.True(ack.AnonymizedRecords >= 2, "the account and its audit rows are kept without personal data");

        var stored = await ReadUserAsync(user.Id);
        var denied = await DenylistedAsync(sessionId);
        Assert.Multiple(
            () => Assert.False(stored.IsActive),
            () => Assert.Equal(UserStatus.Offboarded, stored.Status),
            () => Assert.Equal(UserDeactivationReason.CustomerErased, stored.DeactivationReason),
            () => Assert.NotEqual(_email, stored.Email.Value),
            () => Assert.DoesNotContain(_email.Split('@')[0], stored.Email.Value),
            () => Assert.Equal("Deleted", stored.Name),
            () => Assert.Null(stored.PhoneNumber),
            () => Assert.False(stored.MfaEnabled),
            () => Assert.True(denied, "the open session is still accepted")
        );
        Assert.Equal(0, await CountSecurityRowsAsync(user.Id));
        Assert.Equal(3, await CountSecurityRowsAsync(other.Id));
        await AssertAuditWithoutPersonalDataAsync(user.Id);

        Assert.NotEqual(HttpStatusCode.OK, (await LoginAsync(tenant.Id, _email)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(tenant.Id, _otherEmail)).StatusCode);

        // Restaurar el cliente no la devuelve y repetir el borrado no cambia nada.
        await DeliverAsync(
            new CustomerReactivatedIntegrationEvent
            {
                TenantId = tenant.Id,
                CustomerId = _customerId,
                ReactivatedByUserId = Guid.NewGuid(),
                ReactivatedAtUtc = DateTime.UtcNow,
            }
        );
        var retry = (
            await DeliverAsync(Erasure(tenant.Id, attempt: 2))
        ).FindSingleTrackedMessageOfType<CustomerErasureStepCompletedIntegrationEvent>();
        Assert.Equal(0, retry.AnonymizedRecords);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.False((await ReadUserAsync(user.Id)).IsActive);
    }

    private CustomerErasureRequestedIntegrationEvent Erasure(Guid tenantId, int attempt = 1) =>
        new()
        {
            TenantId = tenantId,
            CustomerId = _customerId,
            ErasureId = Guid.NewGuid(),
            RequestedByUserId = Guid.NewGuid(),
            RequestedAtUtc = DateTime.UtcNow,
            Attempt = attempt,
        };

    private async Task<Tenant> SeedTenantAsync()
    {
        var tenant = Tenant
            .Register(Guid.NewGuid(), "Office", $"t{Guid.NewGuid():N}", TenantKind.Customer, "America/New_York")
            .Value;
        await using var db = NewContext(tenant.Id);
        db.Add(tenant);
        await db.SaveChangesAsync();
        return tenant;
    }

    private async Task<User> SeedPortalUserAsync(Guid tenantId, Guid customerId, string email)
    {
        string hash;
        using (var scope = _factory.Services.CreateScope())
            hash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Password);

        var user = User.Register(
            tenantId,
            "Paula",
            "Client",
            email,
            hash,
            UserActorType.CustomerPortal,
            customerId
        ).Value;
        Assert.True(user.UpdatePhoneNumber(Phone).IsSuccess);
        await using var db = NewContext(tenantId);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    // MFA activo con sus factores, un dispositivo de confianza y una línea de auditoría con IP.
    private static async Task SeedSecurityRowsAsync(Guid tenantId, Guid userId)
    {
        await using var db = NewContext(tenantId);
        var user = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId);
        user.EnableMfa();
        db.MfaMethods.Add(MfaMethod.Create(tenantId, userId, MfaMethodType.Email, null, user.Email.Value).Value);
        db.RecoveryCodes.Add(RecoveryCode.Create(tenantId, userId, $"hash-{Guid.NewGuid():N}"));
        db.TrustedDevices.Add(
            TrustedDevice.Create(tenantId, userId, $"device-{Guid.NewGuid():N}", "Mozilla/5.0", TimeSpan.FromDays(30))
        );
        db.AuthAuditLogs.Add(
            AuthAuditLog.Record(
                tenantId,
                userId,
                AuthAuditAction.UserDeactivated,
                true,
                "203.0.113.7",
                "Mozilla/5.0",
                null,
                detailsJson: $$"""{"email":"{{user.Email.Value}}"}"""
            )
        );
        await db.SaveChangesAsync();
    }

    // Sesiones, tokens de refresco, factores MFA, códigos de recuperación y dispositivos de confianza.
    private static async Task<int> CountSecurityRowsAsync(Guid userId)
    {
        await using var db = NewContext(Guid.Empty);
        return await db.UserSessions.IgnoreQueryFilters().CountAsync(x => x.UserId == userId)
            + await db.RefreshTokens.IgnoreQueryFilters().CountAsync(x => x.UserId == userId)
            + await db.MfaMethods.IgnoreQueryFilters().CountAsync(x => x.UserId == userId)
            + await db.RecoveryCodes.IgnoreQueryFilters().CountAsync(x => x.UserId == userId)
            + await db.TrustedDevices.IgnoreQueryFilters().CountAsync(x => x.UserId == userId);
    }

    private static async Task AssertAuditWithoutPersonalDataAsync(Guid userId)
    {
        await using var db = NewContext(Guid.Empty);
        var rows = await db
            .AuthAuditLogs.IgnoreQueryFilters()
            .Where(x => x.UserId == userId || x.TargetId == userId)
            .ToListAsync();
        Assert.NotEmpty(rows);
        Assert.All(
            rows,
            row =>
            {
                Assert.Null(row.IpAddress);
                Assert.Null(row.UserAgent);
                Assert.DoesNotContain("@", row.DetailsJson ?? string.Empty);
            }
        );
    }

    private Task<HttpResponseMessage> LoginAsync(Guid tenantId, string email) =>
        _factory
            .CreateClient()
            .PostAsJsonAsync(
                "/auth/login",
                new
                {
                    Email = email,
                    Password,
                    TenantId = tenantId,
                    AccountKind = "Portal",
                }
            );

    // Como llega por Rabbit: publicado, sin respuesta.
    private Task<ITrackedSession> DeliverAsync(object integrationEvent) =>
        _factory
            .Services.GetRequiredService<IHost>()
            .TrackActivity()
            .Timeout(TimeSpan.FromSeconds(30))
            .ExecuteAndWaitAsync(context => context.PublishAsync(integrationEvent));

    private async Task<bool> DenylistedAsync(Guid sessionId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAccessTokenDenylist>().IsSessionDeniedAsync(sessionId);
    }

    private static async Task<Guid> SingleActiveSessionAsync(Guid userId)
    {
        await using var db = NewContext(Guid.Empty);
        return Assert.Single(
            await db
                .UserSessions.IgnoreQueryFilters()
                .Where(session => session.UserId == userId && session.RevokedAtUtc == null)
                .Select(session => session.Id)
                .ToListAsync()
        );
    }

    private static async Task<User> ReadUserAsync(Guid userId)
    {
        await using var db = NewContext(Guid.Empty);
        return await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(user => user.Id == userId);
    }

    private static AuthDbContext NewContext(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new FixedTenant(tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => tenantId != Guid.Empty;

        public void SetTenant(Guid id) { }
    }
}
