using BuildingBlocks.Messaging.AuthIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Customer.Application.Privacy;
using TaxVision.Customer.Domain.Privacy;
using TaxVision.Customer.Infrastructure.Erasure;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>PB-08 (D-94) contra SQL real: el pedido de borrado de un miembro del equipo entra una vez en la bandeja.</summary>
public sealed class PrivacyRequestStaffIntegrationTests(CustomerTemporaryDatabase database)
    : IClassFixture<CustomerTemporaryDatabase>
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _staff = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task A_team_member_deletion_request_lands_once_in_the_office_inbox()
    {
        await ConsumeAsync();
        await ConsumeAsync();

        await using var db = database.NewContext(_tenant);
        var rows = await new PrivacyRequestRepository(db).ListAsync(
            _tenant,
            includeClosed: false,
            CancellationToken.None
        );
        var row = Assert.Single(rows);
        Assert.Equal(PrivacyRequestSubject.StaffMember, row.Request.Subject);
        Assert.Equal(_staff, row.Request.StaffUserId);
        Assert.Null(row.Request.CustomerId);

        var response = PrivacyRequestResponse.From(
            row.Request,
            row.CustomerDisplayName,
            DateOnly.FromDateTime(DateTime.UtcNow)
        );
        Assert.Equal("Ana Lopez", response.CustomerDisplayName);
        Assert.Equal("ana@office.test", response.StaffEmail);
        Assert.Equal(PrivacyRequestKind.Erasure, response.Kind);
    }

    private async Task ConsumeAsync()
    {
        await using var db = database.NewContext(_tenant);
        await StaffPrivacyDeletionRequestedConsumer.Handle(
            new StaffPrivacyDeletionRequestedIntegrationEvent
            {
                TenantId = _tenant,
                UserId = _staff,
                DisplayName = "Ana Lopez",
                Email = "ana@office.test",
                RequestedAtUtc = DateTime.UtcNow,
            },
            new PrivacyRequestRepository(db),
            db,
            NullLogger<StaffPrivacyDeletionRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }
}
