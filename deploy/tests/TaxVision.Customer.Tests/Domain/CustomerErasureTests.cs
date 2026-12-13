using TaxVision.Customer.Domain.Addresses;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.Erasure;
using TaxVision.Customer.Domain.Privacy;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Domain;

/// <summary>PB-07: "Delete client", sus bloqueos y la bandeja de solicitudes de privacidad.</summary>
public sealed class CustomerErasureTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Anonymize_removes_personal_data_and_archives_the_client()
    {
        var customer = NewCustomer();

        var result = customer.Anonymize(Admin, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal("Deleted client", customer.DisplayName);
        Assert.Equal("Deleted client", customer.PersonalName!.DisplayName);
        Assert.Null(customer.PrimaryEmail);
        Assert.Null(customer.PrimaryPhone);
        Assert.Null(customer.DateOfBirth);
        Assert.False(customer.ContactPolicy.EmailEnabled);
        Assert.False(customer.ContactPolicy.SmsEnabled);
        Assert.Equal(CustomerStatus.Archived, customer.Status);
        Assert.Equal(Now, customer.AnonymizedAtUtc);
        Assert.Equal(Admin, customer.AnonymizedByUserId);
        Assert.True(customer.IsAnonymized);
    }

    [Fact]
    public void A_deleted_client_cannot_be_deleted_again_nor_reactivated()
    {
        var customer = NewCustomer();
        customer.Anonymize(Admin, Now);

        Assert.Equal(CustomerErasureErrors.AlreadyErased, customer.Anonymize(Admin, Now).Error);
        Assert.Equal(CustomerErasureErrors.AlreadyErased, customer.Reactivate(Admin).Error);
    }

    [Fact]
    public void A_return_signed_within_the_retention_period_blocks_until_its_date()
    {
        var signedAt = Now.AddYears(-1);

        var blockers = CustomerErasurePolicy.Evaluate(0, 0, signedAt, 3, Now);

        var blocker = Assert.Single(blockers);
        Assert.Equal(CustomerErasurePolicy.ReturnRetentionCode, blocker.Code);
        Assert.Equal(signedAt.AddYears(3), blocker.AvailableOnUtc);
        Assert.Contains("6107", blocker.Reason);
    }

    [Fact]
    public void A_return_older_than_the_retention_period_does_not_block()
    {
        Assert.Empty(CustomerErasurePolicy.Evaluate(0, 0, Now.AddYears(-4), 3, Now));
    }

    [Fact]
    public void Legal_holds_block_without_a_date()
    {
        var blockers = CustomerErasurePolicy.Evaluate(2, 1, null, 3, Now);

        Assert.Equal(
            [CustomerErasurePolicy.FileLegalHoldCode, CustomerErasurePolicy.SignatureLegalHoldCode],
            blockers.Select(b => b.Code)
        );
        Assert.All(blockers, b => Assert.Null(b.AvailableOnUtc));
    }

    [Fact]
    public void The_erasure_completes_when_every_service_confirms_and_repeats_are_ignored()
    {
        var erasure = CustomerErasure.Start(Tenant, Guid.NewGuid(), Admin, Now).Value;

        Assert.True(erasure.RecordStep("Billing", Now, 2, 0, 0, ["InvoiceAmounts"]));
        Assert.False(erasure.RecordStep("Billing", Now, 2, 0, 0, []));
        foreach (var service in CustomerErasure.ParticipantServices.Where(s => s != "Billing"))
        {
            Assert.Null(erasure.CompletedAtUtc);
            erasure.RecordStep(service, Now.AddMinutes(1), 0, 1, 0, []);
        }

        Assert.Equal(Now.AddMinutes(1), erasure.CompletedAtUtc);
        Assert.Empty(erasure.PendingServices);
        Assert.True(erasure.Retry(Now).IsFailure);
    }

    [Theory]
    [InlineData("Auth")]
    [InlineData("Notification")]
    [InlineData("Reminder")]
    [InlineData("Documents")]
    [InlineData("Postmaster")]
    public void The_erasure_waits_for_the_portal_account_notices_reminders_documents_and_sent_emails(string service)
    {
        Assert.Contains(service, CustomerErasure.ParticipantServices);
    }

    [Fact]
    public void A_privacy_request_takes_its_deadline_from_the_settings()
    {
        var received = new DateOnly(2026, 12, 1);

        var request = PrivacyRequest
            .Receive(Tenant, PrivacyRequestKind.Access, Guid.NewGuid(), " Copy of my data ", received, 45, Admin, Now)
            .Value;

        Assert.Equal(received.AddDays(45), request.DueOn);
        Assert.Equal(PrivacyRequestStatus.Open, request.Status);
        Assert.Equal("Copy of my data", request.Details);
        Assert.False(request.IsOverdue(received.AddDays(45)));
        Assert.True(request.IsOverdue(received.AddDays(46)));
    }

    [Fact]
    public void Closing_a_privacy_request_needs_a_response_and_then_it_is_final()
    {
        var request = PrivacyRequest
            .Receive(
                Tenant,
                PrivacyRequestKind.Correction,
                Guid.NewGuid(),
                null,
                new DateOnly(2026, 12, 1),
                45,
                Admin,
                Now
            )
            .Value;

        Assert.Equal(
            PrivacyRequestErrors.ResponseRequired,
            request.ChangeStatus(PrivacyRequestStatus.Completed, " ", Admin, Now).Error
        );
        Assert.True(request.ChangeStatus(PrivacyRequestStatus.Completed, "Address corrected.", Admin, Now).IsSuccess);
        Assert.Equal("Address corrected.", request.Response);
        Assert.Equal(
            PrivacyRequestErrors.Closed,
            request.ChangeStatus(PrivacyRequestStatus.InProgress, null, Admin, Now).Error
        );
    }

    [Fact]
    public void Only_a_deletion_request_can_start_Delete_client()
    {
        var access = PrivacyRequest
            .Receive(Tenant, PrivacyRequestKind.Access, Guid.NewGuid(), null, new DateOnly(2026, 12, 1), 45, Admin, Now)
            .Value;
        var erasure = PrivacyRequest
            .Receive(
                Tenant,
                PrivacyRequestKind.Erasure,
                Guid.NewGuid(),
                null,
                new DateOnly(2026, 12, 1),
                45,
                Admin,
                Now
            )
            .Value;
        var erasureId = Guid.NewGuid();

        Assert.Equal(PrivacyRequestErrors.NotErasure, access.LinkErasure(erasureId, Now).Error);
        Assert.True(erasure.LinkErasure(erasureId, Now).IsSuccess);
        Assert.Equal(PrivacyRequestStatus.InProgress, erasure.Status);
        Assert.Equal(erasureId, erasure.ErasureId);
    }

    [Fact]
    public void Privacy_settings_never_go_below_the_section_6107_minimum()
    {
        var settings = PrivacySettings.Defaults();

        Assert.Equal(45, settings.RequestDeadlineDays);
        Assert.Equal(3, settings.ReturnRetentionYears);
        Assert.True(settings.Update(30, 2, Now).IsFailure);
        Assert.True(settings.Update(30, 7, Now).IsSuccess);
        Assert.Equal(7, settings.ReturnRetentionYears);
    }

    private static DomainCustomer NewCustomer()
    {
        var customer = DomainCustomer
            .Register(
                Tenant,
                CustomerKind.Individual,
                PersonalName.Create("Ana", "Lopez").Value,
                null,
                EmailAddress.Create("ana@example.test").Value,
                PhoneNumber.Create("+13055550100").Value,
                Language.En,
                Admin,
                dateOfBirth: new DateOnly(1980, 1, 2)
            )
            .Value;
        customer.AddAddress(
            AddressKind.Home,
            AddressValue.Create("1 Main St", "Miami", "33101", "US", region: "FL").Value,
            true,
            Admin
        );
        return customer;
    }
}
