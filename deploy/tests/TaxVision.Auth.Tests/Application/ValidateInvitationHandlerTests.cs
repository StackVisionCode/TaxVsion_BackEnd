using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Invitations.Queries;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using Xunit;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Validación anónima por token para la página de aceptar invitación: reporta el estado efectivo y la
/// oficina del token (para branding), sin mutar. Un token desconocido → "Invalid"; un Pending vencido → "Expired".</summary>
public sealed class ValidateInvitationHandlerTests
{
    private const string RawToken = "raw-token";
    private const string HashValue = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public async Task Pending_returns_status_email_actor_and_tenant_brand()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Manfer", "manfer", TenantKind.Customer, "America/Santo_Domingo").Value;
        var invitation = Pending(tenantId, "newhire@example.com", UserActorType.TenantEmployee);

        var result = await ValidateInvitationHandler.Handle(
            new ValidateInvitationQuery(RawToken),
            new FakeInvitationRepo(invitation),
            new FakeTokenService(),
            new FakeTenantRegistry(tenant),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("Pending", result.Value.Status);
        Assert.Equal("newhire@example.com", result.Value.Email);
        Assert.Equal("TenantEmployee", result.Value.ActorType);
        Assert.NotNull(result.Value.Tenant);
        Assert.Equal("manfer", result.Value.Tenant!.SubDomain);
        Assert.Equal(tenantId, result.Value.Tenant.Id);
    }

    [Fact]
    public async Task Unknown_token_returns_Invalid_without_tenant()
    {
        var result = await ValidateInvitationHandler.Handle(
            new ValidateInvitationQuery(RawToken),
            new FakeInvitationRepo(null),
            new FakeTokenService(),
            new FakeTenantRegistry(null),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("Invalid", result.Value.Status);
        Assert.Null(result.Value.Tenant);
        Assert.Null(result.Value.Email);
    }

    [Fact]
    public async Task Accepted_invitation_reports_Accepted()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Manfer", "manfer", TenantKind.Customer, "America/Santo_Domingo").Value;
        var invitation = Pending(tenantId, "used@example.com", UserActorType.CustomerPortal, Guid.NewGuid());
        invitation.Accept(Guid.NewGuid(), DateTime.UtcNow);

        var result = await ValidateInvitationHandler.Handle(
            new ValidateInvitationQuery(RawToken),
            new FakeInvitationRepo(invitation),
            new FakeTokenService(),
            new FakeTenantRegistry(tenant),
            CancellationToken.None
        );

        Assert.Equal("Accepted", result.Value.Status);
        Assert.Equal("CustomerPortal", result.Value.ActorType);
    }

    [Fact]
    public async Task Portal_invitation_returns_the_registered_name_locked()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Manfer", "manfer", TenantKind.Customer, "America/Santo_Domingo").Value;
        var invitation = Pending(tenantId, "client@example.com", UserActorType.CustomerPortal);
        invitation.RecordInviteeName("Ana", "Gomez");

        var result = await Validate(invitation, tenant);

        Assert.Equal("Ana", result.FirstName);
        Assert.Equal("Gomez", result.LastName);
        Assert.True(result.NamesLocked);
    }

    [Fact]
    public async Task Operator_invitation_returns_the_invited_name_locked()
    {
        var tenant = Tenant
            .Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "America/New_York")
            .Value;
        var invitation = Pending(PlatformTenant.Id, "carlos@example.com", UserActorType.PlatformAdmin);
        invitation.RecordInviteeName("Carlos", "Diaz");

        var result = await Validate(invitation, tenant);

        Assert.Equal(("Carlos", "Diaz"), (result.FirstName, result.LastName));
        Assert.True(result.NamesLocked);
    }

    // Un enlace viejo (aceptado o cancelado) no muestra el nombre del invitado.
    [Fact]
    public async Task Invitation_that_is_no_longer_pending_does_not_return_the_name()
    {
        var tenant = Tenant
            .Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "America/New_York")
            .Value;
        var accepted = Pending(PlatformTenant.Id, "carlos@example.com", UserActorType.PlatformAdmin);
        accepted.RecordInviteeName("Carlos", "Diaz");
        accepted.Accept(Guid.NewGuid(), DateTime.UtcNow);
        var cancelled = Pending(PlatformTenant.Id, "ana@example.com", UserActorType.PlatformAdmin);
        cancelled.RecordInviteeName("Ana", "Gomez");
        cancelled.Cancel(Guid.NewGuid(), DateTime.UtcNow);

        foreach (var invitation in new[] { accepted, cancelled })
        {
            var result = await Validate(invitation, tenant);
            Assert.Null(result.FirstName);
            Assert.Null(result.LastName);
            Assert.False(result.NamesLocked);
        }
    }

    [Fact]
    public async Task Employee_or_unnamed_portal_invitation_keeps_the_name_editable()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Manfer", "manfer", TenantKind.Customer, "America/Santo_Domingo").Value;
        var employee = Pending(tenantId, "newhire@example.com", UserActorType.TenantEmployee);
        employee.RecordInviteeName("Ana", "Gomez");
        var business = Pending(tenantId, "office@example.com", UserActorType.CustomerPortal);

        var forEmployee = await Validate(employee, tenant);
        var forBusiness = await Validate(business, tenant);

        Assert.False(forEmployee.NamesLocked);
        Assert.Null(forEmployee.FirstName);
        Assert.False(forBusiness.NamesLocked);
        Assert.Null(forBusiness.FirstName);
    }

    private static async Task<InvitationValidationResponse> Validate(Invitation invitation, Tenant tenant) =>
        (
            await ValidateInvitationHandler.Handle(
                new ValidateInvitationQuery(RawToken),
                new FakeInvitationRepo(invitation),
                new FakeTokenService(),
                new FakeTenantRegistry(tenant),
                CancellationToken.None
            )
        ).Value;

    private static Invitation Pending(Guid tenantId, string email, UserActorType actorType, Guid? customerId = null) =>
        Invitation
            .Create(
                tenantId,
                email,
                actorType,
                customerId: actorType == UserActorType.CustomerPortal ? customerId ?? Guid.NewGuid() : null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: HashValue,
                expiresAtUtc: DateTime.UtcNow.AddDays(1),
                roleIdsJson: null
            )
            .Value;

    private sealed class FakeInvitationRepo(Invitation? invitation) : IInvitationRepository
    {
        public Task<IReadOnlyList<Invitation>> ListPendingStaffSentByAsync(
            Guid tenantId,
            Guid invitedByUserId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<Invitation>>([]);

        public Task<Invitation?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
            Task.FromResult(invitation);

        public Task<Invitation?> GetByIdAsync(Guid invitationId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> HasPendingAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<Invitation?> GetPendingAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(Invitation invitation, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> CountPendingAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<Invitation> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            InvitationStatus? status,
            int page,
            int size,
            Guid? customerId = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeTokenService : IInvitationTokenService
    {
        public InvitationToken Generate() => throw new NotSupportedException();

        public string Hash(string rawToken) => HashValue;
    }

    private sealed class FakeTenantRegistry(Tenant? tenant) : ITenantRegistry
    {
        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(tenant);

        public Task UpsertCreatedAsync(
            Guid tenantId,
            string name,
            string subDomain,
            TenantKind kind,
            string defaultTimeZoneId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task SetActiveAsync(Guid tenantId, bool isActive, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SetBillingBlockedAsync(
            Guid tenantId,
            bool blocked,
            string? reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }
}
