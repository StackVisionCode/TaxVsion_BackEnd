using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Tests.Domain;

/// <summary>PB-08 (D-94): el pedido de borrado de un miembro del equipo llega a la bandeja de privacidad de su oficina.</summary>
public sealed class StaffPrivacyRequestTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_team_member_deletion_request_is_an_open_erasure_about_that_member()
    {
        var received = DateOnly.FromDateTime(Now);

        var result = PrivacyRequest.ReceiveFromStaff(
            Tenant,
            Staff,
            " Ana Lopez ",
            "ana@office.test",
            " Please delete my account ",
            received,
            45,
            Now
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var request = result.Value;
        Assert.Equal(PrivacyRequestSubject.StaffMember, request.Subject);
        Assert.Equal(PrivacyRequestKind.Erasure, request.Kind);
        Assert.Equal(PrivacyRequestStatus.Open, request.Status);
        Assert.Null(request.CustomerId);
        Assert.Equal(Staff, request.StaffUserId);
        Assert.Equal("Ana Lopez", request.StaffDisplayName);
        Assert.Equal("ana@office.test", request.StaffEmail);
        Assert.Equal("Please delete my account", request.Details);
        Assert.Equal(received.AddDays(45), request.DueOn);
        Assert.Equal(Staff, request.CreatedByUserId);
        Assert.Equal(Tenant, request.TenantId);
    }

    [Fact]
    public void A_team_member_request_needs_the_member_and_never_starts_delete_client()
    {
        Assert.True(
            PrivacyRequest
                .ReceiveFromStaff(Tenant, Guid.Empty, "Ana", null, null, DateOnly.FromDateTime(Now), 45, Now)
                .IsFailure
        );

        var request = PrivacyRequest
            .ReceiveFromStaff(Tenant, Staff, "Ana", null, null, DateOnly.FromDateTime(Now), 45, Now)
            .Value;

        Assert.Equal(PrivacyRequestErrors.StaffRequest, request.LinkErasure(Guid.NewGuid(), Now).Error);
        Assert.True(
            request.ChangeStatus(PrivacyRequestStatus.Completed, "Account removed.", Guid.NewGuid(), Now).IsSuccess
        );
    }

    [Fact]
    public void A_client_request_keeps_the_client_subject()
    {
        var request = PrivacyRequest
            .Receive(
                Tenant,
                PrivacyRequestKind.Access,
                Guid.NewGuid(),
                null,
                DateOnly.FromDateTime(Now),
                45,
                Staff,
                Now
            )
            .Value;

        Assert.Equal(PrivacyRequestSubject.Client, request.Subject);
        Assert.Null(request.StaffUserId);
    }
}
