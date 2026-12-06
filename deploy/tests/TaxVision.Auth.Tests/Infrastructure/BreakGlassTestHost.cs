using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>
/// Oficina de plataforma en EF en memoria con los repositorios reales y el outbox que solo publica al confirmar.
/// Lo confirmado queda en <see cref="Published"/>.
/// </summary>
internal sealed class BreakGlassTestHost : IAsyncDisposable
{
    public const string Email = "rescue@taxoffix.test";

    // Hash con forma PBKDF2 válida; no corresponde a ninguna contraseña.
    public static readonly string PasswordHash =
        Convert.ToBase64String(new byte[16]) + "." + Convert.ToBase64String(new byte[32]);

    private BreakGlassTestHost(ServiceProvider provider) => Provider = provider;

    public ServiceProvider Provider { get; }
    public List<object> Published { get; } = [];
    public InMemorySessionRepository Sessions { get; } = new();
    public FakeAuthAuditWriter Audit { get; } = new();
    public Guid OwnerRoleId { get; private set; }

    public IServiceScopeFactory ScopeFactory => Provider.GetRequiredService<IServiceScopeFactory>();

    public static async Task<BreakGlassTestHost> CreateAsync(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        var databaseName = Guid.NewGuid().ToString();
        BreakGlassTestHost? host = null;
        services.AddDbContext<AuthDbContext>(options =>
            options
                .UseInMemoryDatabase(databaseName)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        );
        services.AddScoped(sp =>
            RecordingAuthDbContextOutbox.Create(sp.GetRequiredService<AuthDbContext>(), host!.Published)
        );
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IPlatformOwners, PlatformOwners>();
        services.AddScoped<IBreakGlassAccounts, BreakGlassAccounts>();
        services.AddScoped<ITenantAdminLock, NoLock>();
        services.AddSingleton<IAuthAuditWriter>(_ => host!.Audit);
        services.AddSingleton<ISessionRepository>(_ => host!.Sessions);
        services.AddSingleton<IAccessTokenDenylist, RecordingAccessTokenDenylist>();
        services.AddSingleton<ISessionRevocationPublisher, RecordingSessionRevocationPublisher>();
        services.AddScoped<SessionAccessCutoff>();
        services.AddSingleton<ICredentialTokenRepository, InMemoryCredentialTokenRepository>();
        configure?.Invoke(services);
        host = new BreakGlassTestHost(services.BuildServiceProvider());
        await host.SeedPlatformAsync();
        return host;
    }

    public static IOptions<PlatformAuditOptions> AuditOn => Options.Create(new PlatformAuditOptions { Enabled = true });

    public async Task<User> AddOperatorAsync(string email, bool owner, bool active = true)
    {
        var user = User.Register(
            PlatformTenant.Id,
            "Olga",
            "Operator",
            email,
            PasswordHash,
            UserActorType.PlatformAdmin
        ).Value;
        if (!active)
            Assert.True(user.Deactivate(Guid.NewGuid(), DateTime.UtcNow).IsSuccess);
        await SaveAsync(user, owner);
        return user;
    }

    public async Task<User> AddBreakGlassAsync(DateTime activatedAtUtc, bool active = true)
    {
        var user = User.RegisterBreakGlass(
            "Rescue",
            "Account",
            Email,
            PasswordHash,
            activatedAtUtc,
            User.BreakGlassMaxLifetime
        ).Value;
        if (!active)
            Assert.True(user.ExpireBreakGlass(activatedAtUtc + User.BreakGlassMaxLifetime).IsSuccess);
        await SaveAsync(user, owner: true);
        return user;
    }

    public async Task<User?> FindAsync(Guid id)
    {
        await using var scope = Provider.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<AuthDbContext>()
            .Users.IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(user => user.Id == id);
    }

    public async Task<User?> FindByEmailAsync(string email)
    {
        await using var scope = Provider.CreateAsyncScope();
        var users = await scope
            .ServiceProvider.GetRequiredService<AuthDbContext>()
            .Users.IgnoreQueryFilters()
            .AsNoTracking()
            .ToListAsync();
        return users.SingleOrDefault(user => user.Email == email);
    }

    public async Task<bool> IsOwnerAsync(Guid userId)
    {
        await using var scope = Provider.CreateAsyncScope();
        return await new PlatformOwners(scope.ServiceProvider.GetRequiredService<AuthDbContext>()).IsOwnerAsync(
            userId,
            CancellationToken.None
        );
    }

    public ValueTask DisposeAsync() => Provider.DisposeAsync();

    private async Task SeedPlatformAsync()
    {
        await using var scope = Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Tenants.Add(Tenant.Register(PlatformTenant.Id, "Platform", "platformops", TenantKind.Platform, "UTC").Value);
        var ownerRole = Role.Create(PlatformTenant.Id, Role.SystemPlatformOwner, null, isSystem: true).Value;
        OwnerRoleId = ownerRole.Id;
        db.Roles.Add(ownerRole);
        await db.SaveChangesAsync();
    }

    private async Task SaveAsync(User user, bool owner)
    {
        await using var scope = Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Users.Add(user);
        if (owner)
            db.UserRoles.Add(UserRole.Create(user.Id, OwnerRoleId, null));
        await db.SaveChangesAsync();
    }

    private sealed class NoLock : ITenantAdminLock
    {
        public Task AcquireAsync(Guid tenantId, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>Las pruebas llaman directo a la ejecución: el ciclo de vida no interviene.</summary>
    public sealed class NoopLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }
}

/// <summary>Guarda cada línea ya formateada para revisar qué queda en el log.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) => Messages.Add(formatter(state, exception));
}
