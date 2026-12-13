using TaxVision.Customer.Application.Customers.FiscalProfiles;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.FiscalProfiles;
using Xunit;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;
using FakeProtector = TaxVision.Customer.Tests.Application.CustomerProfileUpdateFromFormRequestedConsumerTests.FakeProtector;

namespace TaxVision.Customer.Tests.Application;

// F3-01 (SP-30): el AGI se guarda cifrado; el valor en claro de antes solo se lee hasta que el job lo mueve.
public sealed class FiscalAgiTests
{
    private static readonly Guid ByUser = Guid.NewGuid();
    private readonly FakeProtector _protector = new();

    [Fact]
    public void The_agi_is_stored_only_as_cipher_and_reads_back()
    {
        var customer = NewCustomer();

        customer.SetFiscalProfile(
            subjectKind: FiscalSubjectKind.Individual,
            taxIdentifierCipher: [1, 2, 3],
            taxIdentifierBlindIndex: "blind-index",
            taxIdentifierLast4: "6789",
            filingStatus: FilingStatus.Single,
            priorYearAgiCipher: FiscalAgi.Protect(42_000.50m, _protector),
            isReturningCustomer: false,
            refundBankAccountCipher: null,
            refundBankRoutingCipher: null,
            byUserId: ByUser
        );

        var profile = customer.FiscalProfile!;
        Assert.NotNull(profile.PriorYearAgiCipher);
        Assert.Null(profile.LegacyPriorYearAgi);
        Assert.Equal(42_000.50m, FiscalAgi.Read(profile, _protector));
    }

    [Fact]
    public void Without_an_agi_nothing_is_encrypted()
    {
        Assert.Null(FiscalAgi.Protect(null, _protector));
        Assert.Null(FiscalAgi.Read(null, _protector));
    }

    [Fact]
    public void Moving_the_legacy_value_encrypts_it_and_clears_the_plain_column()
    {
        // Una fila de antes de la migración: el AGI solo en la columna en claro.
        var customer = NewCustomer();
        customer.SetFiscalProfile(
            FiscalSubjectKind.Individual,
            [1, 2, 3],
            "blind-index",
            "6789",
            null,
            null,
            false,
            null,
            null,
            ByUser
        );
        var profile = customer.FiscalProfile!;
        typeof(CustomerFiscalProfile)
            .GetProperty(nameof(CustomerFiscalProfile.LegacyPriorYearAgi))!
            .SetValue(profile, 55_000m);

        Assert.Equal(55_000m, FiscalAgi.Read(profile, _protector));
        Assert.True(FiscalAgi.MoveLegacy(profile, _protector));

        Assert.Null(profile.LegacyPriorYearAgi);
        Assert.Equal(55_000m, FiscalAgi.Read(profile, _protector));
        Assert.False(FiscalAgi.MoveLegacy(profile, _protector));
    }

    private static DomainCustomer NewCustomer()
    {
        var name = PersonalName.Create("Grace", "Hopper").Value;
        var email = EmailAddress.Create($"grace-{Guid.NewGuid():N}@example.com").Value;
        return DomainCustomer
            .Register(Guid.NewGuid(), CustomerKind.Individual, name, null, email, null, Language.En, ByUser)
            .Value;
    }
}
