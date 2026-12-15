using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Credentials.Administration;
using TaxVision.Auth.Application.Credentials.Commands;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.Credentials;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Un Owner o Administrator cambia el email de otro operador: link al correo nuevo, el login no cambia hasta
/// confirmar y, al confirmar, el operador sale de todas sus sesiones.
/// </summary>
public sealed class OperatorEmailChangeTests
{
    private const string Reason = "Moved to the company mailbox";
    private const string NewEmail = "carlos@taxoffix.test";

    private readonly AccountSessionFixture _world = new(UserActorType.PlatformAdmin);
    private readonly InMemoryCredentialTokenRepository _credentials = new();
    private readonly FakeMessageBus _bus = new();
    private readonly User _target;

    public OperatorEmailChangeTests()
    {
        _target = User.Register(
            PlatformTenant.Id,
            "Carlos",
            "Diaz",
            "carlos@example.com",
            "hashed:secret",
            UserActorType.PlatformAdmin
        ).Value;
        _world.Users.Add(_target);
    }

    [Fact]
    public async Task Sends_a_link_to_the_new_address_and_keeps_the_current_login()
    {
        var result = await RequestAsync(_target.Id);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal("carlos@example.com", _target.Email);
        var verification = Assert.Single(_credentials.EmailVerifications);
        Assert.Equal(NewEmail, verification.NewEmail);
        Assert.Equal(result.Value.ExpiresAtUtc, verification.ExpiresAtUtc);
        var evt = Assert.Single(_bus.Published.OfType<EmailChangeRequestedIntegrationEvent>());
        Assert.Equal("PlatformAdmin", evt.ActorType);
        Assert.Equal("carlos@example.com", evt.CurrentEmail);
        Assert.Equal(NewEmail, evt.NewEmail);
        Assert.Null(evt.RawToken);
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorEmailChangeHandler.Action, audit.Action);
        Assert.Equal(_target.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task The_audit_keeps_both_addresses_masked()
    {
        await RequestAsync(_target.Id);

        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal("{\"email\":\"c***@example.com\"}", audit.BeforeJson);
        Assert.Equal("{\"email\":\"c***@taxoffix.test\"}", audit.AfterJson);
    }

    [Fact]
    public async Task Requires_a_reason()
    {
        var result = await RequestAsync(_target.Id, reason: null);

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Cannot_change_your_own_email()
    {
        var result = await RequestAsync(_world.Admin.Id);

        Assert.Equal(OperatorEmailChangeHandler.SelfChange.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Only_an_owner_changes_an_owner()
    {
        var owners = new PlatformOwnerGuardTests.FakePlatformOwners([_target.Id], activeCount: 2);

        var result = await RequestAsync(_target.Id, owners: owners);

        Assert.Equal(PlatformOwnerGuard.OwnerTargetRequiresOwner.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task An_inactive_operator_is_not_changed()
    {
        Assert.True(_target.Deactivate(_world.Admin.Id, DateTime.UtcNow).IsSuccess);

        var result = await RequestAsync(_target.Id);

        Assert.Equal(OperatorEmailChangeHandler.OperatorInactive.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task An_address_used_by_another_operator_is_rejected()
    {
        var result = await RequestAsync(_target.Id, newEmail: _world.Admin.Email);

        Assert.Equal("User.EmailConflict", result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Office_users_are_not_operators()
    {
        var office = User.Register(
            Guid.NewGuid(),
            "Eva",
            "Staff",
            "eva@example.com",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        _world.Users.Add(office);

        var result = await RequestAsync(office.Id);

        Assert.Equal("User.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task Confirming_the_new_address_closes_every_session_of_the_operator()
    {
        await _world.StartWorkspaceSessionAsync();
        await _world.StartWorkspaceSessionAsync();
        _credentials.EmailVerifications.Add(
            EmailVerificationToken.Create(
                PlatformTenant.Id,
                _world.Admin.Id,
                NewEmail,
                _world.TokenService.Hash("raw-operator-confirm"),
                TimeSpan.FromHours(24),
                requestedByUserId: _target.Id
            )
        );

        var confirmed = await ConfirmEmailChangeHandler.Handle(
            new ConfirmEmailChangeCommand("raw-operator-confirm"),
            _credentials,
            _world.TokenService,
            _world.Users,
            _world.Audit,
            _world.Request,
            _world.Correlation,
            _world.UnitOfWork,
            _bus,
            new SessionAccessCutoff(_world.Sessions, _world.Denylist, new RecordingSessionRevocationPublisher()),
            CancellationToken.None
        );

        Assert.True(confirmed.IsSuccess, confirmed.IsFailure ? confirmed.Error.Message : null);
        Assert.Equal(NewEmail, _world.Admin.Email);
        Assert.Empty(await _world.Sessions.GetActiveSessionsByUserAsync(_world.Admin.Id));
    }

    private Task<Result<OperatorEmailChangeResponse>> RequestAsync(
        Guid targetId,
        string? reason = Reason,
        string newEmail = NewEmail,
        IPlatformOwners? owners = null
    ) =>
        OperatorEmailChangeHandler.Handle(
            new RequestOperatorEmailChangeCommand(targetId, _world.Admin.Id, newEmail, reason),
            _world.Users,
            _credentials,
            _world.TokenService,
            new AccountTokenProtectionTests.CapturingAccountTokenProtector(),
            _world.Tenants,
            _world.Audit,
            _world.Request,
            _world.Correlation,
            Options.Create(new CredentialAdministrationOptions()),
            Options.Create(new PlatformAuditOptions { Enabled = true }),
            _world.UnitOfWork,
            _bus,
            owners ?? NoPlatformOwners.Instance,
            CancellationToken.None
        );
}
