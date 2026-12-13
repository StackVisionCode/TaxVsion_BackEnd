using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F5-L05: el operador ve el personal y las invitaciones de una oficina cliente como metadatos (correo
/// enmascarado, nunca la IP) y reenvía o cancela una invitación con motivo, por el agregado.
/// </summary>
public sealed class ListTenantMembersQueryTests
{
    private static readonly Guid Office = Guid.Parse("30000000-0000-0000-0000-0000000005a1");
    private static readonly Guid OtherOffice = Guid.Parse("30000000-0000-0000-0000-0000000005a2");
    private const string Reason = "The office asked us to resend this invitation.";

    [Fact]
    public async Task Masks_emails_and_never_returns_ip()
    {
        var context = new Context();

        var result = await context.MembersAsync(Office);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var members = result.Value.Members;
        Assert.Equal(2, members.Count);
        Assert.All(members, member => Assert.DoesNotContain("office.test", member.MaskedEmail.Split('@')[0]));
        Assert.Contains(members, member => member.MaskedEmail == "s***@office.test");
        Assert.DoesNotContain(members, member => member.UserId == context.Client.Id);
        Assert.Equal(1, result.Value.PendingInvitationCount);

        // Ni la respuesta ni sus filas exponen una IP o el correo completo.
        AssertNoIpOrRawEmail(typeof(PlatformTenantMembersResponse));
        AssertNoIpOrRawEmail(typeof(PlatformTenantMemberResponse));
        AssertNoIpOrRawEmail(typeof(PlatformTenantInvitationResponse));

        var invitations = await context.InvitationsAsync(Office);
        Assert.True(invitations.IsSuccess);
        var invitation = Assert.Single(invitations.Value.Items);
        Assert.Equal("n***@office.test", invitation.MaskedEmail);

        // Lectura sensible auditada con el sello del operador.
        var audits = context.Bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().ToList();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, audit => Assert.True(audit.IsSensitiveRead));
        Assert.All(audits, audit => Assert.Equal(Office, audit.TargetTenantId));
        Assert.All(audits, audit => Assert.Equal(AuthOperatorStamps.OperatorId, audit.OperatorUserId));
    }

    [Fact]
    public async Task Names_by_id_leave_out_clients_and_emails_and_audit_once()
    {
        var context = new Context();

        var result = await context.NamesAsync([.. context.People.Select(person => person.Id), Guid.NewGuid()]);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.NotEmpty(result.Value);
        Assert.DoesNotContain(result.Value, member => member.UserId == context.Client.Id);
        AssertNoIpOrRawEmail(typeof(PlatformMemberNameResponse));
        var audit = AuthOperatorStamps.SingleAudit(context.Bus.Published);
        Assert.Equal(GetMemberNamesHandler.ReadAction, audit.Action);
        Assert.True(audit.IsSensitiveRead);

        Assert.Equal(GetMemberNamesHandler.TooMany, (await context.NamesAsync([])).Error);
        var tooMany = Enumerable.Range(0, GetMemberNamesHandler.MaxIds + 1).Select(_ => Guid.NewGuid());
        Assert.Equal(GetMemberNamesHandler.TooMany, (await context.NamesAsync([.. tooMany])).Error);
    }

    [Fact]
    public async Task Rejects_platform_tenant()
    {
        var context = new Context();

        Assert.Equal(PlatformOfficeErrors.OfficeNotCustomer, (await context.MembersAsync(PlatformTenant.Id)).Error);
        Assert.Equal(PlatformOfficeErrors.OfficeNotFound, (await context.MembersAsync(Guid.NewGuid())).Error);
        Assert.Equal(PlatformOfficeErrors.OfficeNotCustomer, (await context.InvitationsAsync(PlatformTenant.Id)).Error);
        Assert.Empty(context.Bus.Published);
    }

    [Fact]
    public async Task Resend_and_cancel_require_reason()
    {
        var context = new Context();

        var resend = await context.ResendAsync(Office, context.Pending.Id, "short");
        var cancel = await context.CancelAsync(Office, context.Pending.Id, null);

        Assert.True(resend.IsFailure);
        Assert.True(cancel.IsFailure);
        Assert.Equal(InvitationStatus.Pending, context.Pending.Status);
        Assert.Equal(0, context.Pending.ResendCount);
        Assert.Empty(context.Bus.Published);
    }

    [Fact]
    public async Task Resend_reissues_the_invitation_audits_and_emails_without_the_operator_name()
    {
        var context = new Context();

        var result = await context.ResendAsync(Office, context.Pending.Id, Reason);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(1, context.Pending.ResendCount);
        Assert.Equal(1, context.UnitOfWork.SaveChangesCallCount);

        var email = Assert.Single(context.Bus.Published.OfType<InvitationCreatedIntegrationEvent>());
        Assert.True(email.IsResend);
        Assert.Equal(Office, email.TenantId);
        Assert.Equal("Sam Person", email.InviterName);

        var audit = AuthOperatorStamps.SingleAudit(context.Bus.Published);
        Assert.Equal(PlatformOfficeInvitations.ResentAction, audit.Action);
        Assert.Equal(Office, audit.TargetTenantId);
        Assert.Equal(Reason, audit.Reason);

        // La oficina lo ve en su auditoría, sin el id ni la IP del operador.
        var log = Assert.Single(context.Audit.Logs);
        Assert.Equal(AuthAuditAction.InvitationResent, log.Action);
        Assert.Equal(Office, log.TenantId);
        Assert.Null(log.UserId);
        Assert.Null(log.IpAddress);
    }

    [Fact]
    public async Task Cancel_goes_through_the_aggregate_and_is_audited()
    {
        var context = new Context();

        var result = await context.CancelAsync(Office, context.Pending.Id, Reason);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(InvitationStatus.Cancelled, context.Pending.Status);
        Assert.Equal(
            PlatformOfficeInvitations.CancelledAction,
            AuthOperatorStamps.SingleAudit(context.Bus.Published).Action
        );
        Assert.Equal(AuthAuditAction.InvitationCancelled, Assert.Single(context.Audit.Logs).Action);

        // Ya cancelada: el agregado la rechaza.
        Assert.True((await context.CancelAsync(Office, context.Pending.Id, Reason)).IsFailure);
    }

    [Fact]
    public async Task Rejects_invitation_of_another_office_or_of_a_client()
    {
        var context = new Context();

        var otherOffice = await context.CancelAsync(OtherOffice, context.Pending.Id, Reason);
        var portal = await context.CancelAsync(Office, context.PortalInvitation.Id, Reason);
        var platform = await context.ResendAsync(PlatformTenant.Id, context.Pending.Id, Reason);

        Assert.Equal("Invitation.NotFound", otherOffice.Error.Code);
        Assert.Equal("Invitation.NotFound", portal.Error.Code);
        Assert.Equal(PlatformOfficeErrors.OfficeNotCustomer, platform.Error);
        Assert.Equal(InvitationStatus.Pending, context.Pending.Status);
        Assert.Equal(InvitationStatus.Pending, context.PortalInvitation.Status);
        Assert.Empty(context.Bus.Published);
    }

    [Theory]
    [InlineData(nameof(PlatformTenantMembersController.Members), PlatformPermissions.TenantsUsersRead)]
    [InlineData(nameof(PlatformTenantMembersController.Invitations), PlatformPermissions.TenantsUsersRead)]
    [InlineData(nameof(PlatformTenantMembersController.ResendInvitation), PlatformPermissions.TenantsUsersManage)]
    [InlineData(nameof(PlatformTenantMembersController.CancelInvitation), PlatformPermissions.TenantsUsersManage)]
    public void Each_endpoint_requires_its_permission(string actionName, string permission)
    {
        var action = typeof(PlatformTenantMembersController).GetMethod(actionName)!;

        Assert.Equal(
            HasPermissionAttribute.PolicyPrefix + permission,
            action.GetCustomAttribute<HasPermissionAttribute>()!.Policy
        );
        Assert.Equal(
            "auth/platform/tenants/{tenantId:guid}",
            typeof(PlatformTenantMembersController).GetCustomAttribute<RouteAttribute>()!.Template
        );
    }

    private static void AssertNoIpOrRawEmail(Type type)
    {
        var names = type.GetProperties().Select(property => property.Name).ToList();
        Assert.DoesNotContain(names, name => name.Contains("Ip", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name == "Email");
    }

    private sealed class Context
    {
        public Context()
        {
            Tenants.Add(Tenant.Register(Office, "Members Office", "members-office", TenantKind.Customer, "UTC").Value);
            Tenants.Add(Tenant.Register(OtherOffice, "Other Office", "other-office", TenantKind.Customer, "UTC").Value);
            Tenants.Add(Tenant.Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "UTC").Value);

            Admin = Person(Office, "sam", UserActorType.TenantAdmin);
            Person(Office, "eve", UserActorType.TenantEmployee);
            Client = Person(Office, "cleo", UserActorType.CustomerPortal);
            Person(OtherOffice, "otto", UserActorType.TenantEmployee);

            Pending = Invite(Office, "nina@office.test", UserActorType.TenantEmployee, null);
            PortalInvitation = Invite(Office, "pat@office.test", UserActorType.CustomerPortal, Guid.NewGuid());
            Invite(OtherOffice, "olga@office.test", UserActorType.TenantEmployee, null);
        }

        public FakeMessageBus Bus { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public FakeAuthAuditWriter Audit { get; } = new();
        public InMemoryTenantRegistry Tenants { get; } = new();
        public InMemoryUserRepository Users { get; } = new();
        public List<User> People { get; } = [];
        public InMemoryInvitations Invitations { get; } = new();
        public User Admin { get; }
        public User Client { get; }
        public Invitation Pending { get; }
        public Invitation PortalInvitation { get; }

        public Task<Result<PlatformTenantMembersResponse>> MembersAsync(Guid tenantId) =>
            ListTenantMembersHandler.Handle(
                new ListTenantMembersQuery(tenantId, AuthOperatorStamps.Operator),
                Tenants,
                new InMemoryMembersReader(People, Invitations),
                Invitations,
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        public Task<Result<IReadOnlyList<PlatformMemberNameResponse>>> NamesAsync(IReadOnlyList<Guid> userIds) =>
            GetMemberNamesHandler.Handle(
                new GetMemberNamesQuery(userIds, AuthOperatorStamps.Operator),
                new InMemoryMembersReader(People, Invitations),
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        public Task<Result<PagedResult<PlatformTenantInvitationResponse>>> InvitationsAsync(Guid tenantId) =>
            ListTenantInvitationsHandler.Handle(
                new ListTenantInvitationsQuery(tenantId, Operator: AuthOperatorStamps.Operator),
                Tenants,
                new InMemoryMembersReader(People, Invitations),
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        public Task<Result<PlatformTenantInvitationActionResponse>> ResendAsync(
            Guid tenantId,
            Guid invitationId,
            string? reason
        ) =>
            ResendTenantInvitationHandler.Handle(
                new ResendTenantInvitationCommand(
                    AuthOperatorStamps.OperatorId,
                    tenantId,
                    invitationId,
                    reason,
                    AuthOperatorStamps.Operator
                ),
                Tenants,
                Invitations,
                Users,
                new FixedTokens(),
                new NoProtector(),
                Audit,
                new AvatarCorrelation(),
                Options.Create(new InvitationOptions()),
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        public Task<Result<PlatformTenantInvitationActionResponse>> CancelAsync(
            Guid tenantId,
            Guid invitationId,
            string? reason
        ) =>
            CancelTenantInvitationHandler.Handle(
                new CancelTenantInvitationCommand(
                    AuthOperatorStamps.OperatorId,
                    tenantId,
                    invitationId,
                    reason,
                    AuthOperatorStamps.Operator
                ),
                Tenants,
                Invitations,
                Audit,
                new AvatarCorrelation(),
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        private User Person(Guid tenantId, string name, UserActorType actorType)
        {
            var customerId = actorType == UserActorType.CustomerPortal ? Guid.NewGuid() : (Guid?)null;
            var user = User.Register(
                tenantId,
                char.ToUpperInvariant(name[0]) + name[1..],
                "Person",
                $"{name}@office.test",
                "hash",
                actorType,
                customerId
            ).Value;
            Users.Add(user);
            People.Add(user);
            return user;
        }

        private Invitation Invite(Guid tenantId, string email, UserActorType actorType, Guid? customerId)
        {
            var invitation = Invitation
                .Create(
                    tenantId,
                    email,
                    actorType,
                    customerId,
                    tenantId == Office ? Admin.Id : null,
                    new string('a', 64),
                    DateTime.UtcNow.AddDays(3)
                )
                .Value;
            Invitations.Items.Add(invitation);
            return invitation;
        }
    }

    /// <summary>Lector en memoria: solo staff de la oficina pedida, como el real con su tenant explícito.</summary>
    private sealed class InMemoryMembersReader(List<User> users, InMemoryInvitations invitations)
        : IPlatformOfficeMembersReader
    {
        public Task<IReadOnlyList<PlatformOfficeMemberRow>> ListStaffAsync(
            Guid tenantId,
            int take,
            CancellationToken ct
        ) =>
            Task.FromResult<IReadOnlyList<PlatformOfficeMemberRow>>(
                users
                    .Where(user =>
                        user.TenantId == tenantId
                        && user.ActorType is UserActorType.TenantAdmin or UserActorType.TenantEmployee
                    )
                    .Take(take)
                    .Select(user => new PlatformOfficeMemberRow(user, null, ["Tenant Admin"]))
                    .ToList()
            );

        public Task<IReadOnlyList<User>> FindStaffAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<User>>(
                users
                    .Where(user =>
                        userIds.Contains(user.Id)
                        && user.ActorType is UserActorType.TenantAdmin or UserActorType.TenantEmployee
                    )
                    .ToList()
            );

        public Task<PagedResult<Invitation>> ListStaffInvitationsAsync(
            Guid tenantId,
            InvitationStatus? status,
            int page,
            int size,
            CancellationToken ct
        )
        {
            var rows = invitations
                .Items.Where(invitation =>
                    invitation.TenantId == tenantId
                    && invitation.ActorType is UserActorType.TenantAdmin or UserActorType.TenantEmployee
                    && (status is null || invitation.Status == status)
                )
                .ToList();
            return Task.FromResult(new PagedResult<Invitation>(rows, page, size, rows.Count));
        }
    }

    internal sealed class InMemoryInvitations : IInvitationRepository
    {
        public List<Invitation> Items { get; } = [];

        public Task<Invitation?> GetByIdAsync(Guid invitationId, CancellationToken ct = default) =>
            Task.FromResult(Items.FirstOrDefault(invitation => invitation.Id == invitationId));

        public Task<Invitation?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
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

        public Task<IReadOnlyList<Invitation>> ListPendingStaffSentByAsync(
            Guid tenantId,
            Guid invitedByUserId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<int> CountPendingAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(
                Items.Count(invitation =>
                    invitation.TenantId == tenantId
                    && invitation.Status == InvitationStatus.Pending
                    && invitation.ActorType is UserActorType.TenantAdmin or UserActorType.TenantEmployee
                )
            );

        public Task<(IReadOnlyList<Invitation> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            InvitationStatus? status,
            int page,
            int size,
            Guid? customerId = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FixedTokens : IInvitationTokenService
    {
        public InvitationToken Generate() => new("raw-token", new string('b', 64));

        public string Hash(string rawToken) => new('b', 64);
    }

    private sealed class NoProtector : IAccountTokenProtector
    {
        public BuildingBlocks.Messaging.ClientFormsIntegrationEvents.ProtectedPayload? Protect(
            string schema,
            BuildingBlocks.Messaging.ClientFormsIntegrationEvents.ProtectedPayloadBinding binding,
            string rawToken
        ) => null;
    }
}
