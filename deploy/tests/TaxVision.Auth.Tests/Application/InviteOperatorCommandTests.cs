using System.Text.Json;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F1-L10: el alta de un operador es solo por invitación, con rol de plataforma, motivo y auditoría.</summary>
public sealed class InviteOperatorCommandTests
{
    private const string Reason = "New support agent for the night shift";

    private readonly AccountSessionFixture _world = new(UserActorType.PlatformAdmin);
    private readonly InMemoryInvitationRepository _invitations = new();
    private readonly InMemoryPlanLimitsStore _limits = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Requires_at_least_one_role()
    {
        var result = await InviteAsync([], SupportRole());

        Assert.Equal("Operator.RoleRequired", result.Error.Code);
        Assert.Empty(_invitations.Invitations);
    }

    [Fact]
    public async Task Requires_a_reason()
    {
        var role = SupportRole();

        var result = await InviteAsync([role.Id], role, reason: "short");

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Empty(_invitations.Invitations);
    }

    // Un no Owner no invita con permisos que él mismo no tiene.
    [Fact]
    public async Task A_non_owner_cannot_invite_with_a_role_above_their_own()
    {
        var role = SupportRole();

        var result = await InviteAsync([role.Id], role, owners: NoPlatformOwners.Instance);

        Assert.Equal(PlatformGrantCeiling.AboveOwn.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Rejects_owner_role()
    {
        var owner = Role.Create(PlatformTenant.Id, Role.SystemPlatformOwner, null, isSystem: true).Value;

        var result = await InviteAsync([owner.Id], owner);

        Assert.Equal("Role.OwnerViaDedicatedEndpoint", result.Error.Code);
        Assert.Empty(_invitations.Invitations);
    }

    [Fact]
    public async Task Rejects_office_roles()
    {
        var officeRole = Role.Create(Guid.NewGuid(), "Preparer", null).Value;

        var result = await InviteAsync([officeRole.Id], officeRole);

        Assert.Equal("Role.NotFound", result.Error.Code);
        Assert.Empty(_invitations.Invitations);
    }

    [Fact]
    public async Task Records_operator_audit_without_token()
    {
        var role = SupportRole();

        var result = await InviteAsync([role.Id], role);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var invitation = Assert.Single(_invitations.Invitations);
        Assert.Equal(PlatformTenant.Id, invitation.TenantId);
        Assert.Equal(UserActorType.PlatformAdmin, invitation.ActorType);
        Assert.Equal(("Carlos", "Diaz"), (invitation.InviteeFirstName, invitation.InviteeLastName));

        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorInvitationHandlers.InvitedAction, audit.Action);
        Assert.Equal("Invitation", audit.ResourceType);
        Assert.Equal(invitation.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
        var serialized = JsonSerializer.Serialize(audit);
        Assert.DoesNotContain("invite-1", serialized);
        Assert.DoesNotContain("carlos@example.com", serialized);
        Assert.Contains(role.Id.ToString(), serialized);

        // Guardar antes de publicar: la invitación sale primero y la auditoría después.
        Assert.IsType<InvitationCreatedIntegrationEvent>(_bus.Published[0]);
    }

    // El token solo viaja por correo: ni con la opción de desarrollo que lo devuelve sale en la respuesta.
    [Fact]
    public async Task Operator_invitation_response_never_contains_the_token()
    {
        var role = SupportRole();

        var result = await InviteAsync([role.Id], role, returnRawToken: true);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var serialized = JsonSerializer.Serialize(result.Value);
        Assert.DoesNotContain("invite-1", serialized);
        Assert.DoesNotContain("token", serialized, StringComparison.OrdinalIgnoreCase);
        var declared = typeof(TaxVision.Auth.Api.Controllers.PlatformOperatorsController)
            .GetMethod(nameof(TaxVision.Auth.Api.Controllers.PlatformOperatorsController.Invite))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute), false)
            .Cast<Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute>()
            .Single(attribute => attribute.StatusCode == 200)
            .Type;
        Assert.DoesNotContain(
            declared.GetProperties(),
            property => property.Name.Contains("Token", StringComparison.OrdinalIgnoreCase)
        );
    }

    // V2-F4-L05: la invitación pendiente muestra a quién se invitó y con qué roles.
    [Fact]
    public async Task Pending_invitation_lists_invitee_name_and_roles()
    {
        var role = SupportRole();
        Assert.True((await InviteAsync([role.Id], role)).IsSuccess);

        var listed = await TaxVision.Auth.Application.Invitations.Queries.GetInvitationsHandler.Handle(
            new TaxVision.Auth.Application.Invitations.Queries.GetInvitationsQuery(
                PlatformTenant.Id,
                InvitationStatus.Pending
            ),
            _invitations,
            CancellationToken.None
        );

        var item = Assert.Single(listed.Value.Items);
        Assert.Equal(("Carlos", "Diaz"), (item.InviteeFirstName, item.InviteeLastName));
        Assert.Equal([role.Id], item.RoleIds);
    }

    [Fact]
    public async Task Resend_rejects_office_invitations()
    {
        var invitation = await SeedInvitationAsync(Guid.NewGuid(), UserActorType.TenantEmployee);

        var result = await ResendAsync(invitation.Id);

        Assert.Equal("Invitation.NotFound", result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Resend_records_operator_audit()
    {
        var invitation = await SeedInvitationAsync(PlatformTenant.Id, UserActorType.PlatformAdmin);

        var result = await ResendAsync(invitation.Id);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorInvitationHandlers.ResentAction, audit.Action);
        Assert.Equal(invitation.Id.ToString(), audit.ResourceId);
    }

    [Fact]
    public async Task Revoke_requires_a_reason()
    {
        var invitation = await SeedInvitationAsync(PlatformTenant.Id, UserActorType.PlatformAdmin);

        var result = await RevokeAsync(invitation.Id, reason: null);

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Equal(InvitationStatus.Pending, invitation.Status);
    }

    [Fact]
    public async Task Revoke_cancels_and_records_operator_audit()
    {
        var invitation = await SeedInvitationAsync(PlatformTenant.Id, UserActorType.PlatformAdmin);

        var result = await RevokeAsync(invitation.Id, Reason);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(InvitationStatus.Cancelled, invitation.Status);
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorInvitationHandlers.RevokedAction, audit.Action);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task Revoke_rejects_office_invitations()
    {
        var invitation = await SeedInvitationAsync(Guid.NewGuid(), UserActorType.TenantEmployee);

        var result = await RevokeAsync(invitation.Id, Reason);

        Assert.Equal("Invitation.NotFound", result.Error.Code);
        Assert.Equal(InvitationStatus.Pending, invitation.Status);
    }

    private static Role SupportRole()
    {
        var role = Role.Create(PlatformTenant.Id, "Support", null, targetActorType: UserActorType.PlatformAdmin).Value;
        Assert.True(role.SetPermissions([PlatformPermission.Id]).IsSuccess);
        return role;
    }

    private static readonly Permission PlatformPermission = Permission.Seed(
        Guid.NewGuid(),
        "platform.config.read",
        "platform",
        "desc",
        isCustomerPortal: false,
        isAssignableByTenant: false,
        platformOnly: true
    );

    private Task<Result<OperatorInvitationResponse>> InviteAsync(
        IReadOnlyList<Guid> roleIds,
        Role seeded,
        string? reason = Reason,
        bool returnRawToken = false,
        IPlatformOwners? owners = null
    ) =>
        InviteOperatorHandler.Handle(
            new InviteOperatorCommand(_world.Admin.Id, "Carlos@Example.com", "Carlos", "Diaz", roleIds, reason),
            _world.Users,
            _world.Tenants,
            _invitations,
            new SequentialInvitationTokenService(),
            new NullAccountTokenProtector(),
            CreateInvitationTests.SeededRoles.With([seeded], [PlatformPermission]),
            _limits,
            _world.Audit,
            _world.Request,
            _world.Correlation,
            Options.Create(new InvitationOptions { ReturnRawToken = returnRawToken }),
            AuditOn,
            _world.UnitOfWork,
            _bus,
            ApplicationAccessTestKit.Gate(_limits),
            PortalAccountsTestKit.Guard(_limits, new FixedPortalAccountCounts(0, 0)),
            owners ?? new PlatformOwnerGuardTests.FakePlatformOwners([_world.Admin.Id], activeCount: 2),
            CancellationToken.None
        );

    private Task<Result> ResendAsync(Guid invitationId) =>
        ResendOperatorInvitationHandler.Handle(
            new ResendOperatorInvitationCommand(invitationId, _world.Admin.Id),
            _invitations,
            _world.Users,
            _world.Tenants,
            new SequentialInvitationTokenService(),
            new NullAccountTokenProtector(),
            _world.Audit,
            _world.Request,
            _world.Correlation,
            Options.Create(new InvitationOptions()),
            AuditOn,
            _world.UnitOfWork,
            _bus,
            CancellationToken.None
        );

    private Task<Result> RevokeAsync(Guid invitationId, string? reason) =>
        RevokeOperatorInvitationHandler.Handle(
            new RevokeOperatorInvitationCommand(invitationId, _world.Admin.Id, reason),
            _invitations,
            _world.Users,
            _world.Audit,
            _world.Request,
            _world.Correlation,
            AuditOn,
            _world.UnitOfWork,
            _bus,
            CancellationToken.None
        );

    private async Task<Invitation> SeedInvitationAsync(Guid tenantId, UserActorType actorType)
    {
        var invitation = Invitation
            .Create(
                tenantId,
                "pending@example.com",
                actorType,
                customerId: null,
                invitedByUserId: _world.Admin.Id,
                tokenHash: new SequentialInvitationTokenService().Hash("seed"),
                expiresAtUtc: DateTime.UtcNow.AddDays(7)
            )
            .Value;
        invitation.MarkSent();
        await _invitations.AddAsync(invitation, CancellationToken.None);
        return invitation;
    }

    private static IOptions<PlatformAuditOptions> AuditOn =>
        Options.Create(new PlatformAuditOptions { Enabled = true });
}
