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
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Un Owner manda a un operador el link para poner una clave nueva; el forgot público no sirve para operadores.</summary>
public sealed class OperatorPasswordResetLinkTests
{
    private const string Reason = "Forgot the password after the holidays";

    private readonly AccountSessionFixture _world = new(UserActorType.PlatformAdmin);
    private readonly InMemoryCredentialTokenRepository _credentials = new();
    private readonly FakeMessageBus _bus = new();
    private readonly User _target;

    public OperatorPasswordResetLinkTests()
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
    public async Task Sends_a_sealed_link_to_the_console_and_records_the_audit()
    {
        var result = await SendAsync(_target.Id);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(ResetLinkIssueOutcome.Issued, result.Value.Outcome);
        var evt = Assert.Single(_bus.Published.OfType<PasswordResetRequestedIntegrationEvent>());
        Assert.Equal(_target.Id, evt.UserId);
        Assert.Equal("PlatformAdmin", evt.ActorType);
        Assert.Equal("Administrative", evt.Origin);
        Assert.Equal("platform_owner", evt.RequestedByRole);
        Assert.Null(evt.RawToken);
        Assert.NotNull(evt.ProtectedToken);
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorCredentialHandlers.PasswordResetLinkSentAction, audit.Action);
        Assert.Equal(_target.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task A_repeat_within_a_minute_returns_the_pending_link_without_another_email()
    {
        await SendAsync(_target.Id);
        _bus.Published.Clear();

        var again = await SendAsync(_target.Id);

        Assert.Equal(ResetLinkIssueOutcome.AlreadyPending, again.Value.Outcome);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Requires_a_reason()
    {
        var result = await SendAsync(_target.Id, reason: null);

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Cannot_send_a_link_to_yourself()
    {
        var result = await SendAsync(_world.Admin.Id);

        Assert.Equal(OperatorCredentialHandlers.SelfReset.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Only_an_owner_resets_an_owner()
    {
        var owners = new PlatformOwnerGuardTests.FakePlatformOwners([_target.Id], activeCount: 2);

        var result = await SendAsync(_target.Id, owners);

        Assert.Equal(PlatformOwnerGuard.OwnerTargetRequiresOwner.Code, result.Error.Code);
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

        var result = await SendAsync(office.Id);

        Assert.Equal("User.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task An_inactive_operator_gets_no_link()
    {
        Assert.True(_target.Deactivate(_world.Admin.Id, DateTime.UtcNow).IsSuccess);

        var result = await SendAsync(_target.Id);

        Assert.Equal(OperatorCredentialHandlers.OperatorInactive.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task The_public_forgot_password_never_issues_a_link_to_an_operator()
    {
        var result = await ForgotPasswordHandler.Handle(
            new ForgotPasswordCommand(_target.Email),
            _world.Users,
            _world.Tenants,
            _credentials,
            _world.TokenService,
            new AccountTokenProtectionTests.CapturingAccountTokenProtector(),
            new NoUserLoginLock(),
            new PermissiveLoginThrottler(),
            _world.Audit,
            _world.Request,
            _world.Correlation,
            _world.UnitOfWork,
            _bus,
            Options.Create(new CredentialAdministrationOptions()),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(_bus.Published.OfType<PasswordResetRequestedIntegrationEvent>());
        Assert.Empty(_credentials.PasswordResets);
    }

    private Task<Result<ResetLinkIssuedResponse>> SendAsync(
        Guid targetId,
        IPlatformOwners? owners = null,
        string? reason = Reason
    ) =>
        SendOperatorPasswordResetLinkHandler.Handle(
            new SendOperatorPasswordResetLinkCommand(targetId, _world.Admin.Id, reason),
            _world.Users,
            _credentials,
            _world.TokenService,
            new AccountTokenProtectionTests.CapturingAccountTokenProtector(),
            _world.Tenants,
            new NoUserLoginLock(),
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
