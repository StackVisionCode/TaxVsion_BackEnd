using TaxVision.Tenant.Domain.Platform;

namespace TaxVision.Tenant.Tests.Domain;

public sealed class PlatformContactTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    private static PlatformSettings Valid() =>
        PlatformSettings
            .Create(
                "TaxOffix",
                "TaxOffix LLC",
                "taxoffix.io",
                "api.taxoffix.io",
                "support@taxoffix.io",
                "sales@taxoffix.io",
                Now
            )
            .Value;

    private static PlatformContact Contact(
        string? email = "Info@TaxOffix.io",
        string? phone = "(728) 215-0020",
        string? line1 = "7901 4th St N",
        string? line2 = "Suite 300",
        string? city = "St. Petersburg",
        string? state = "fl",
        string? postalCode = "33702",
        string? country = null
    ) => PlatformContact.Create(email, phone, line1, line2, city, state, postalCode, country).Value;

    [Fact]
    public void Create_normalizes_email_phone_and_address()
    {
        var contact = Contact();

        Assert.Equal("info@taxoffix.io", contact.ContactEmail);
        Assert.Equal("+17282150020", contact.Phone);
        Assert.NotNull(contact.Address);
        Assert.Equal("7901 4th St N", contact.Address!.Line1);
        Assert.Equal("Suite 300", contact.Address.Line2);
        Assert.Equal("FL", contact.Address.State);
        Assert.Equal("US", contact.Address.Country);
    }

    [Fact]
    public void Everything_is_optional()
    {
        var contact = PlatformContact.Create(" ", "", null, null, null, null, null, null);

        Assert.True(contact.IsSuccess);
        Assert.Null(contact.Value.ContactEmail);
        Assert.Null(contact.Value.Phone);
        Assert.Null(contact.Value.Address);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("728-215-002")]
    [InlineData("phone")]
    public void An_invalid_phone_is_rejected(string phone)
    {
        var contact = PlatformContact.Create(null, phone, null, null, null, null, null, null);

        Assert.True(contact.IsFailure);
        Assert.Equal("PlatformSettings.Phone", contact.Error.Code);
    }

    [Fact]
    public void An_international_phone_keeps_its_country_code()
    {
        var contact = PlatformContact.Create(null, "+52 55 1234 5678", null, null, null, null, null, null);

        Assert.Equal("+525512345678", contact.Value.Phone);
    }

    [Fact]
    public void An_incomplete_address_is_rejected()
    {
        var contact = PlatformContact.Create(null, null, "7901 4th St N", null, "St. Petersburg", null, null, null);

        Assert.True(contact.IsFailure);
        Assert.Equal("PlatformSettings.Address", contact.Error.Code);
    }

    [Fact]
    public void An_invalid_contact_email_is_rejected()
    {
        var contact = PlatformContact.Create("info@", null, null, null, null, null, null, null);

        Assert.True(contact.IsFailure);
        Assert.Equal("PlatformSettings.ContactEmail", contact.Error.Code);
    }

    [Fact]
    public void Update_with_a_contact_changes_it_and_bumps_the_version()
    {
        var settings = Valid();

        var changed = settings.Update(
            "TaxOffix",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "sales@taxoffix.io",
            Guid.NewGuid(),
            Now,
            Contact()
        );

        Assert.True(changed.Value);
        Assert.Equal(2, settings.Version);
        Assert.Equal("+17282150020", settings.Contact.Phone);
        Assert.Equal("St. Petersburg", settings.Contact.Address!.City);
    }

    [Fact]
    public void Update_without_a_contact_keeps_the_current_one()
    {
        var settings = Valid();
        settings.Update(
            "TaxOffix",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "sales@taxoffix.io",
            Guid.NewGuid(),
            Now,
            Contact()
        );

        var changed = settings.Update(
            "TaxOffix Pro",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "sales@taxoffix.io",
            Guid.NewGuid(),
            Now
        );

        Assert.True(changed.Value);
        Assert.Equal("info@taxoffix.io", settings.Contact.ContactEmail);
        Assert.Equal("33702", settings.Contact.Address!.PostalCode);
    }

    [Fact]
    public void Update_with_the_same_contact_changes_nothing()
    {
        var settings = Valid();
        var actor = Guid.NewGuid();
        settings.Update(
            "TaxOffix",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "sales@taxoffix.io",
            actor,
            Now,
            Contact()
        );

        var changed = settings.Update(
            "TaxOffix",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "sales@taxoffix.io",
            actor,
            Now,
            Contact()
        );

        Assert.False(changed.Value);
        Assert.Equal(2, settings.Version);
    }
}
