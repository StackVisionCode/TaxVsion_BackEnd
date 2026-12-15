using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// La oficina bloqueada o cerrada pide sus datos, TaxOffix los libera o no en la consola y nunca se liberan solos.
/// </summary>
public sealed class OfficeExportHandlersTests
{
    private readonly InMemoryTenantRegistry _tenants = new();
    private readonly InMemoryUserRepository _users = new();
    private readonly FakeAuthAuditWriter _audit = new();
    private readonly FakeMessageBus _bus = new();
    private readonly InMemoryOfficeExportRepository _exports;
    private readonly Tenant _office;
    private readonly User _admin;
    private readonly User _employee;
    private readonly User _operator;

    public OfficeExportHandlersTests()
    {
        _office = Tenant.Register(Guid.NewGuid(), "Solid Tax", "solid", TenantKind.Customer, "Etc/UTC").Value;
        _office.SetBillingAccess(true, "Suspended");
        _tenants.Add(_office);
        _admin = Person(_office.Id, "admin@solid.test", UserActorType.TenantAdmin);
        _employee = Person(_office.Id, "staff@solid.test", UserActorType.TenantEmployee);
        _operator = Person(PlatformTenant.Id, "ops@example.test", UserActorType.PlatformAdmin);
        _operator.EnableMfa();
        _users.Add(_admin);
        _users.Add(_employee);
        _users.Add(_operator);
        _exports = new InMemoryOfficeExportRepository([_admin, _employee, _operator]);
    }

    [Fact]
    public async Task A_blocked_office_sends_its_request_and_the_operators_are_told()
    {
        var sent = await SendAsync(_admin);

        Assert.True(sent.IsSuccess);
        Assert.Equal((OfficeExportAccessState.Pending, "EX-1001"), (sent.Value.State, sent.Value.TicketNumber));
        Assert.NotNull(_office.ExportRequestPendingSinceUtc);
        var alert = Assert.Single(_bus.Published.OfType<OfficeExportRequestedIntegrationEvent>());
        Assert.Equal(PlatformTenant.Id, alert.TenantId);
        Assert.Equal(
            ("Solid Tax", "EX-1001", "Blocked", false),
            (alert.OfficeName, alert.TicketNumber, alert.OfficeState, alert.IsReminder)
        );
        var state = Assert.Single(_bus.Published.OfType<OfficeExportStateChangedIntegrationEvent>());
        Assert.Null(state.ResolvedAtUtc);
        Assert.Contains(_audit.Logs, log => log.Action == OfficeExportAudit.OfficeRequested);
    }

    [Fact]
    public async Task A_closed_office_asks_only_inside_its_window()
    {
        Close(DateTime.UtcNow.AddDays(30));
        var sent = await SendAsync(_admin);
        Assert.True(sent.IsSuccess);
        Assert.Equal(OfficeExportOfficeState.Closed, _exports.Requests[0].OfficeState);

        _exports.Requests.Clear();
        _office.ResolveExportRequest(null, DateTime.UtcNow.AddDays(-60), DateTime.UtcNow);
        _office.SetExportWindow(null);
        Close(DateTime.UtcNow.AddDays(-1));
        Assert.Equal(OfficeExportErrors.NotAvailable.Code, (await SendAsync(_admin)).Error.Code);
    }

    [Fact]
    public async Task An_office_in_good_standing_and_its_employees_cannot_ask()
    {
        Assert.Equal(OfficeExportErrors.NotAvailable.Code, (await SendAsync(_employee)).Error.Code);

        _office.SetBillingAccess(false, null);
        Assert.Equal(OfficeExportErrors.NotAvailable.Code, (await SendAsync(_admin)).Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Only_one_request_waits_at_a_time()
    {
        await SendAsync(_admin);

        Assert.Equal(OfficeExportErrors.AlreadyPending.Code, (await SendAsync(_admin)).Error.Code);
        Assert.Single(_exports.Requests);
    }

    [Fact]
    public async Task Releasing_opens_the_downloads_for_the_days_of_the_policy()
    {
        await SendAsync(_admin);
        _bus.Published.Clear();

        var released = await ReleaseAsync(_operator);

        Assert.True(released.IsSuccess);
        Assert.Equal(OfficeExportRequestStatus.Released, released.Value.Status);
        Assert.Equal("admin@solid.test", released.Value.RequestedByEmail);
        var until = released.Value.ReleasedUntilUtc!.Value;
        Assert.InRange(until, DateTime.UtcNow.AddDays(6.9), DateTime.UtcNow.AddDays(7.1));
        Assert.True(_office.IsExportReleased(DateTime.UtcNow));
        Assert.Null(_office.ExportRequestPendingSinceUtc);
        var email = Assert.Single(_bus.Published.OfType<OfficeExportDecidedIntegrationEvent>());
        Assert.Equal(
            (true, "admin@solid.test", "solid.taxoffix.test"),
            (email.Released, email.Email, email.OfficeHost)
        );
        var state = Assert.Single(_bus.Published.OfType<OfficeExportStateChangedIntegrationEvent>());
        Assert.Equal(until, state.ReleasedUntilUtc);
        // El número del pedido es el ticket de la acción: la auditoría de plataforma lo exige.
        var record = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal((OfficeExportAudit.Released, "EX-1001"), (record.Action, record.TicketId));
        // Ya liberado no se pide otra vez.
        Assert.Equal(OfficeExportErrors.AlreadyReleased.Code, (await SendAsync(_admin)).Error.Code);
    }

    [Fact]
    public async Task Declining_needs_a_listed_reason_and_a_note_and_the_office_can_ask_again()
    {
        await SendAsync(_admin);
        Assert.Equal(
            OfficeExportErrors.DeclineNoteRequired.Code,
            (await DeclineAsync(OfficeExportDeclineReason.IdentityNotConfirmed, " ")).Error.Code
        );
        Assert.Equal(
            OfficeExportErrors.DeclineReasonRequired.Code,
            (await DeclineAsync((OfficeExportDeclineReason)99, "note")).Error.Code
        );

        var declined = await DeclineAsync(OfficeExportDeclineReason.IdentityNotConfirmed, "Did not answer the call");

        Assert.True(declined.IsSuccess);
        Assert.False(_office.IsExportReleased(DateTime.UtcNow));
        var seen = await GetOfficeExportAccessHandler.Handle(
            new GetOfficeExportAccessQuery(_office.Id),
            _exports,
            CancellationToken.None
        );
        Assert.Equal(
            (OfficeExportAccessState.Declined, OfficeExportDeclineReason.IdentityNotConfirmed),
            (seen.State, seen.DeclineReason)
        );
        Assert.True((await SendAsync(_admin)).IsSuccess);
    }

    [Fact]
    public async Task Only_a_platform_operator_with_mfa_answers_and_only_once()
    {
        await SendAsync(_admin);
        Assert.Equal(OfficeExportErrors.OperatorNotAllowed.Code, (await ReleaseAsync(_admin)).Error.Code);
        _operator.DisableMfa();
        Assert.Equal(OfficeExportErrors.OperatorNotAllowed.Code, (await ReleaseAsync(_operator)).Error.Code);
        _operator.EnableMfa();

        await ReleaseAsync(_operator);

        Assert.Equal(OfficeExportErrors.NotPending.Code, (await ReleaseAsync(_operator)).Error.Code);
    }

    [Fact]
    public async Task A_request_without_answer_only_repeats_the_alert()
    {
        await SendAsync(_admin);
        _bus.Published.Clear();
        var request = _exports.Requests[0];

        Assert.False(await RemindAsync(request.Id, DateTime.UtcNow.AddDays(1)));
        Assert.True(await RemindAsync(request.Id, DateTime.UtcNow.AddDays(2.1)));

        Assert.True(request.IsPending);
        Assert.False(_office.IsExportReleased(DateTime.UtcNow.AddDays(3)));
        Assert.True(Assert.Single(_bus.Published.OfType<OfficeExportRequestedIntegrationEvent>()).IsReminder);
    }

    [Fact]
    public async Task Coming_back_to_active_withdraws_the_request_and_ends_the_release()
    {
        await SendAsync(_admin);
        var withdrawal = new OfficeExportWithdrawal(_exports, _audit);

        var withdrawn = await withdrawal.ApplyAsync(_office, "corr", CancellationToken.None);

        Assert.NotNull(withdrawn?.ResolvedAtUtc);
        Assert.Equal(OfficeExportRequestStatus.Withdrawn, _exports.Requests[0].Status);
        Assert.Null(_office.ExportRequestPendingSinceUtc);
        Assert.Null(await withdrawal.ApplyAsync(_office, "corr", CancellationToken.None));
    }

    [Fact]
    public async Task The_deadlines_are_kept_within_limits()
    {
        var invalid = await UpdatePolicyAsync(releaseDays: 31, reminderDays: 2);
        var valid = await UpdatePolicyAsync(releaseDays: 10, reminderDays: 3);

        Assert.True(invalid.IsFailure);
        Assert.Equal((10, 3), (valid.Value.ReleaseDays, valid.Value.ReminderDays));
        Assert.Equal(10, _exports.Policy!.ReleaseDays);
    }

    private static User Person(Guid tenantId, string email, UserActorType actor)
    {
        return User.Register(tenantId, "Ada", "Solid", email, "hash", actor).Value;
    }

    private void Close(DateTime windowEndsAtUtc)
    {
        _office.SetActive(false);
        _office.SetExportWindow(windowEndsAtUtc);
    }

    private Task<Result<OfficeExportAccessResponse>> SendAsync(User user)
    {
        return SendOfficeExportRequestHandler.Handle(
            new SendOfficeExportRequestCommand(user.Id, OfficeExportPurpose.KeepRecords, null),
            _users,
            _tenants,
            _exports,
            new ClosedTenantExportWindow(Options.Create(new ClosedTenantExportOptions { Enabled = true })),
            _audit,
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );
    }

    private Task<Result<OfficeExportRequestView>> ReleaseAsync(User actor) =>
        ReleaseOfficeExportHandler.Handle(
            new ReleaseOfficeExportCommand(actor.Id, _exports.Requests[^1].Id, "Called the office back", Stamp(actor)),
            _users,
            _tenants,
            _exports,
            FixedPlatformSettings.For("taxoffix.test"),
            _audit,
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

    private Task<Result<OfficeExportRequestView>> DeclineAsync(OfficeExportDeclineReason reason, string? note) =>
        DeclineOfficeExportHandler.Handle(
            new DeclineOfficeExportCommand(_operator.Id, _exports.Requests[^1].Id, reason, note, Stamp(_operator)),
            _users,
            _tenants,
            _exports,
            FixedPlatformSettings.For("taxoffix.test"),
            _audit,
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

    private Task<bool> RemindAsync(Guid requestId, DateTime nowUtc) =>
        OfficeExportReminderSweep.RemindAsync(
            requestId,
            nowUtc,
            _exports,
            _tenants,
            new FakeUnitOfWork(),
            _bus,
            "corr",
            CancellationToken.None
        );

    private Task<Result<OfficeExportPolicyView>> UpdatePolicyAsync(int releaseDays, int reminderDays) =>
        UpdateOfficeExportPolicyHandler.Handle(
            new UpdateOfficeExportPolicyCommand(
                releaseDays,
                reminderDays,
                "More time to download",
                _operator.Id,
                Stamp(_operator) with
                {
                    TicketRequired = false,
                }
            ),
            _exports,
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

    private static PlatformOperatorStamp Stamp(User actor) =>
        new(actor.Id, "203.0.113.7", "corr-1", TicketRequired: true);
}
