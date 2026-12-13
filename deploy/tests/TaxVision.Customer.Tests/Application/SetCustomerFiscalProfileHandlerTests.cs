using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Customer.Application.Customers.Commands.SetCustomerFiscalProfile;
using TaxVision.Customer.Application.Customers.FiscalProfiles;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.FiscalProfiles;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;
using Fakes = TaxVision.Customer.Tests.Application.CustomerProfileUpdateFromFormRequestedConsumerTests;

namespace TaxVision.Customer.Tests.Application;

/// <summary>F3-02 (SP-29): reemplazar el SSN desde el CRM deja un registro en la ficha del cliente.</summary>
public sealed class SetCustomerFiscalProfileHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    [Fact]
    public async Task Replacing_the_tax_identifier_is_audited_on_the_customer_without_the_value()
    {
        var (customers, customer) = Seed(withTaxIdentifier: "111111111");
        var audit = new Fakes.AuditWriter();

        var result = await HandleAsync(customers, audit, customer.Id, "222222222");

        Assert.True(result.IsSuccess);
        var log = Assert.Single(audit.Logs);
        Assert.Equal(CustomerAuditAction.FiscalProfileTaxIdentifierReplaced, log.Action);
        Assert.Equal(customer.Id, log.CustomerId);
        Assert.Equal(Staff, log.ActorUserId);
        Assert.DoesNotContain("222222222", log.Details ?? string.Empty);
        Assert.DoesNotContain("111111111", log.Details ?? string.Empty);
    }

    [Fact]
    public async Task Saving_the_same_or_a_first_tax_identifier_is_not_a_replacement()
    {
        var (customers, sameCustomer) = Seed(withTaxIdentifier: "111111111");
        var (_, newCustomer) = Seed(withTaxIdentifier: null, customers);
        var audit = new Fakes.AuditWriter();

        await HandleAsync(customers, audit, sameCustomer.Id, "111111111");
        await HandleAsync(customers, audit, newCustomer.Id, "333333333");

        Assert.Empty(audit.Logs);
    }

    private static Task<Result<CustomerFiscalProfileResponse>> HandleAsync(
        Fakes.InMemoryCustomers customers,
        Fakes.AuditWriter audit,
        Guid customerId,
        string taxIdentifier
    ) =>
        SetCustomerFiscalProfileHandler.Handle(
            new SetCustomerFiscalProfileCommand(
                Tenant,
                customerId,
                Staff,
                FiscalSubjectKind.Individual,
                taxIdentifier,
                FilingStatus.Single,
                50000m,
                true,
                null,
                null
            ),
            customers,
            new Fakes.FakeProtector(),
            audit,
            new FixedCorrelationContext(),
            new NoOpUnitOfWork(),
            NullLogger<SetCustomerFiscalProfileCommand>.Instance,
            CancellationToken.None
        );

    private static (Fakes.InMemoryCustomers, DomainCustomer) Seed(
        string? withTaxIdentifier,
        Fakes.InMemoryCustomers? customers = null
    )
    {
        customers ??= new Fakes.InMemoryCustomers();
        var customer = DomainCustomer
            .Register(
                Tenant,
                CustomerKind.Individual,
                PersonalName.Create("Ada", "Lovelace").Value,
                null,
                EmailAddress.Create($"{Guid.NewGuid():N}@example.com").Value,
                PhoneNumber.Create("+18095551234").Value,
                Language.En,
                Staff
            )
            .Value;
        if (withTaxIdentifier is not null)
            customer.SetFiscalProfile(
                FiscalSubjectKind.Individual,
                System.Text.Encoding.UTF8.GetBytes(withTaxIdentifier),
                $"bi:{withTaxIdentifier}",
                withTaxIdentifier[^4..],
                FilingStatus.Single,
                System.Text.Encoding.UTF8.GetBytes("50000"),
                isReturningCustomer: true,
                refundBankAccountCipher: null,
                refundBankRoutingCipher: null,
                byUserId: Staff
            );
        customer.ClearDomainEvents();
        customers.All.Add(customer);
        return (customers, customer);
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }
}
