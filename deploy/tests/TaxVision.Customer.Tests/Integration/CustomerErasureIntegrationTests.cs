using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers.Erasure;
using TaxVision.Customer.Application.Privacy;
using TaxVision.Customer.Domain.Addresses;
using TaxVision.Customer.Domain.ContactPoints;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.Erasure;
using TaxVision.Customer.Domain.FiscalProfiles;
using TaxVision.Customer.Domain.Privacy;
using TaxVision.Customer.Domain.Relations;
using TaxVision.Customer.Infrastructure.Erasure;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;
using TaxVision.Customer.Tests.Application;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>
/// PB-07 contra SQL real (base temporal propia): "Delete client" quita los datos personales del cliente en Customer,
/// pide el borrado a los demás servicios y se bloquea por §6107 o legal hold sin tocar nada.
/// </summary>
public sealed class CustomerErasureIntegrationTests(CustomerTemporaryDatabase database)
    : IClassFixture<CustomerTemporaryDatabase>
{
    private static readonly Guid Admin = Guid.NewGuid();

    private readonly Guid _tenant = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task Delete_client_removes_personal_data_and_asks_every_service()
    {
        var customerId = await SeedAsync();
        var bus = new FakeMessageBus();

        var result = await EraseAsync(customerId, new FakeHolds(), bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        await using var db = database.NewContext(_tenant);
        var row = await db.Customers.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == customerId);
        Assert.Equal("Deleted client", row.DisplayName);
        Assert.Null(row.PrimaryEmail);
        Assert.Null(row.PrimaryPhone);
        Assert.Null(row.DateOfBirth);
        Assert.Equal(CustomerStatus.Archived, row.Status);
        Assert.NotNull(row.AnonymizedAtUtc);
        Assert.Equal(0, await db.CustomerAddresses.IgnoreQueryFilters().CountAsync(a => a.CustomerId == customerId));
        Assert.Equal(
            0,
            await db.CustomerContactPoints.IgnoreQueryFilters().CountAsync(c => c.CustomerId == customerId)
        );
        Assert.Equal(0, await db.CustomerRelations.IgnoreQueryFilters().CountAsync(r => r.CustomerId == customerId));
        Assert.Equal(
            0,
            await db.CustomerFiscalProfiles.IgnoreQueryFilters().CountAsync(f => f.CustomerId == customerId)
        );
        Assert.Equal(
            0,
            await db.CustomerRelationFiscalProfiles.IgnoreQueryFilters().CountAsync(f => f.TenantId == _tenant)
        );

        var requested = Assert.Single(bus.Published.OfType<CustomerErasureRequestedIntegrationEvent>());
        Assert.Equal(customerId, requested.CustomerId);
        Assert.Equal(_tenant, requested.TenantId);
        Assert.Equal(result.Value.ErasureId, requested.ErasureId);
        Assert.Equal(CustomerErasure.ParticipantServices, result.Value.PendingServices);
    }

    [Fact(Timeout = 120_000)]
    public async Task Delete_client_sends_its_emails_to_postmaster_before_erasing_them()
    {
        var primary = $"Ana-{Guid.NewGuid():N}@Example.test";
        var customerId = await SeedAsync(primary);
        var bus = new FakeMessageBus();

        var result = await EraseAsync(customerId, new FakeHolds(), bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var requested = Assert.Single(bus.Published.OfType<CustomerErasureRequestedIntegrationEvent>());
        Assert.NotNull(requested.CustomerEmails);
        Assert.Equal(
            new[] { "ana.alt@example.test", primary.ToLowerInvariant() }.Order(),
            requested.CustomerEmails.Order()
        );
        Assert.Empty(requested.SharedCustomerEmails ?? ["missing"]);
    }

    [Fact(Timeout = 120_000)]
    public async Task An_email_that_another_living_client_uses_goes_as_shared()
    {
        var primary = $"ana-{Guid.NewGuid():N}@example.test";
        var customerId = await SeedAsync(primary);
        await SeedAsync("ANA.ALT@example.test", withAltEmail: false);

        var bus = new FakeMessageBus();
        var result = await EraseAsync(customerId, new FakeHolds(), bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var requested = Assert.Single(bus.Published.OfType<CustomerErasureRequestedIntegrationEvent>());
        Assert.Equal([primary], requested.CustomerEmails ?? []);
        Assert.Equal(["ana.alt@example.test"], requested.SharedCustomerEmails ?? []);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_return_signed_last_year_blocks_and_keeps_the_data()
    {
        var customerId = await SeedAsync();
        var bus = new FakeHolds { LastReturnSignedAtUtc = DateTime.UtcNow.AddYears(-1) };

        var result = await EraseAsync(customerId, bus, new FakeMessageBus());

        Assert.True(result.IsFailure);
        Assert.Equal("Customer.Erasure.Blocked", result.Error.Code);
        Assert.Contains("6107", result.Error.Message);
        await using var db = database.NewContext(_tenant);
        var row = await db.Customers.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == customerId);
        Assert.Equal("Ana Lopez", row.DisplayName);
        Assert.Null(row.AnonymizedAtUtc);
        Assert.Equal(1, await db.CustomerAddresses.IgnoreQueryFilters().CountAsync(a => a.CustomerId == customerId));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_legal_hold_or_an_unreachable_service_blocks_the_deletion()
    {
        var customerId = await SeedAsync();

        var held = await EraseAsync(customerId, new FakeHolds { FileLegalHolds = 1 }, new FakeMessageBus());
        var down = await EraseAsync(customerId, new FakeHolds { SignatureDown = true }, new FakeMessageBus());

        Assert.Equal("Customer.Erasure.Blocked", held.Error.Code);
        Assert.Equal(CustomerErasureErrors.ChecksUnavailable, down.Error);
        await using var db = database.NewContext(_tenant);
        Assert.Null(
            (
                await db.Customers.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == customerId)
            ).AnonymizedAtUtc
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Confirmations_complete_the_erasure_and_close_the_linked_request_link()
    {
        var customerId = await SeedAsync();
        var requestId = await ReceiveErasureRequestAsync(customerId);

        var erased = await EraseAsync(customerId, new FakeHolds(), new FakeMessageBus(), requestId);
        Assert.True(erased.IsSuccess, erased.IsFailure ? erased.Error.Message : null);

        foreach (var service in CustomerErasure.ParticipantServices.Append("Billing"))
        {
            await using var db = database.NewContext(_tenant);
            await CustomerErasureStepCompletedConsumer.Handle(
                new CustomerErasureStepCompletedIntegrationEvent
                {
                    TenantId = _tenant,
                    CustomerId = customerId,
                    ErasureId = erased.Value.ErasureId,
                    Service = service,
                    CompletedAtUtc = DateTime.UtcNow,
                    AnonymizedRecords = 1,
                },
                new CustomerErasureStore(db),
                db,
                CancellationToken.None
            );
        }

        await using var check = database.NewContext(_tenant);
        var status = await GetCustomerErasureHandler.Handle(
            new GetCustomerErasureQuery(_tenant, customerId),
            new CustomerErasureStore(check),
            CancellationToken.None
        );
        Assert.NotNull(status.Value.CompletedAtUtc);
        Assert.Empty(status.Value.PendingServices);
        Assert.Equal(CustomerErasure.ParticipantServices.Count, status.Value.Steps.Count);

        var request = await check
            .Set<PrivacyRequest>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(r => r.Id == requestId);
        Assert.Equal(PrivacyRequestStatus.InProgress, request.Status);
        Assert.Equal(erased.Value.ErasureId, request.ErasureId);
        Assert.Equal(request.ReceivedOn.AddDays(PrivacySettings.DefaultRequestDeadlineDays), request.DueOn);
    }

    /// <summary>Los servicios contestan casi a la vez: cada acuse espera su turno en vez de chocar y reintentar.</summary>
    [Fact(Timeout = 120_000)]
    public async Task Confirmations_that_arrive_together_do_not_collide()
    {
        var customerId = await SeedAsync();
        var erased = await EraseAsync(customerId, new FakeHolds(), new FakeMessageBus());
        Assert.True(erased.IsSuccess, erased.IsFailure ? erased.Error.Message : null);

        await Task.WhenAll(
            CustomerErasure.ParticipantServices.Select(async service =>
            {
                await using var db = database.NewContext(_tenant);
                await using var tx = await db.Database.BeginTransactionAsync();
                await CustomerErasureStepCompletedConsumer.Handle(
                    new CustomerErasureStepCompletedIntegrationEvent
                    {
                        TenantId = _tenant,
                        CustomerId = customerId,
                        ErasureId = erased.Value.ErasureId,
                        Service = service,
                        CompletedAtUtc = DateTime.UtcNow,
                        AnonymizedRecords = 1,
                    },
                    new CustomerErasureStore(db),
                    db,
                    CancellationToken.None
                );
                await tx.CommitAsync();
            })
        );

        await using var check = database.NewContext(_tenant);
        var status = await GetCustomerErasureHandler.Handle(
            new GetCustomerErasureQuery(_tenant, customerId),
            new CustomerErasureStore(check),
            CancellationToken.None
        );
        Assert.NotNull(status.Value.CompletedAtUtc);
        Assert.Equal(CustomerErasure.ParticipantServices.Count, status.Value.Steps.Count);
    }

    private async Task<Guid> ReceiveErasureRequestAsync(Guid customerId)
    {
        await using var db = database.NewContext(_tenant);
        var created = await ReceivePrivacyRequestHandler.Handle(
            new ReceivePrivacyRequestCommand(
                _tenant,
                Admin,
                PrivacyRequestKind.Erasure,
                customerId,
                DateOnly.FromDateTime(DateTime.UtcNow),
                "Please delete my data."
            ),
            new PrivacyRequestRepository(db),
            new CustomerRepository(db),
            db,
            TimeProvider.System,
            CancellationToken.None
        );
        Assert.True(created.IsSuccess, created.IsFailure ? created.Error.Message : null);
        return created.Value.Id;
    }

    private async Task<Result<CustomerErasureResponse>> EraseAsync(
        Guid customerId,
        ICustomerErasureHoldsClient holds,
        FakeMessageBus bus,
        Guid? privacyRequestId = null
    )
    {
        await using var db = database.NewContext(_tenant);
        return await EraseCustomerHandler.Handle(
            new EraseCustomerCommand(_tenant, customerId, Admin, privacyRequestId),
            new CustomerRepository(db),
            new CustomerErasureStore(db),
            holds,
            new PrivacyRequestRepository(db),
            db,
            bus,
            new FixedCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );
    }

    private async Task<Guid> SeedAsync(string? email = null, bool withAltEmail = true)
    {
        var customer = DomainCustomer
            .Register(
                _tenant,
                CustomerKind.Individual,
                PersonalName.Create("Ana", "Lopez").Value,
                null,
                EmailAddress.Create(email ?? $"ana-{Guid.NewGuid():N}@example.test").Value,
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
        if (withAltEmail)
            customer.AddContactPoint(
                ContactPointType.Email,
                "ana.alt@example.test",
                "ana.alt@example.test",
                null,
                false,
                Admin
            );
        Assert.True(
            customer
                .SetFiscalProfile(
                    FiscalSubjectKind.Individual,
                    [1, 2, 3],
                    $"blind-{Guid.NewGuid():N}",
                    "6789",
                    null,
                    null,
                    false,
                    null,
                    null,
                    Admin
                )
                .IsSuccess
        );
        var spouse = customer
            .AddRelation(
                RelationshipKind.Spouse,
                RelationPurpose.TaxHouseholdMember,
                PersonalName.Create("Sam", "Lopez").Value,
                null,
                null,
                new DateOnly(1981, 3, 4),
                null,
                Admin
            )
            .Value;
        spouse.SetFiscalProfile(
            TaxRelationshipRole.Spouse,
            [4, 5, 6],
            $"blind-{Guid.NewGuid():N}",
            "4321",
            2025,
            qualifiesAsDependent: false,
            livedWithTaxpayer: true,
            Admin
        );

        await using var db = database.NewContext(_tenant);
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private sealed class FakeHolds : ICustomerErasureHoldsClient
    {
        public int FileLegalHolds { get; init; }
        public DateTime? LastReturnSignedAtUtc { get; init; }
        public bool SignatureDown { get; init; }

        public Task<Result<CustomerErasureHoldsResponse>> GetFileHoldsAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct
        ) => Task.FromResult(Result.Success(new CustomerErasureHoldsResponse(FileLegalHolds, null)));

        public Task<Result<CustomerErasureHoldsResponse>> GetSignatureHoldsAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct
        ) =>
            Task.FromResult(
                SignatureDown
                    ? Result.Failure<CustomerErasureHoldsResponse>(CustomerErasureErrors.ChecksUnavailable)
                    : Result.Success(new CustomerErasureHoldsResponse(0, LastReturnSignedAtUtc))
            );
    }
}
