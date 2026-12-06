using System.Net;
using System.Text;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform;
using BuildingBlocks.Web.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Platform;

public sealed class PlatformContactInfoTests
{
    [Theory]
    [InlineData("+17282150020", "(728) 215-0020")]
    [InlineData("+525512345678", "+525512345678")]
    [InlineData(null, null)]
    public void Phone_display_formats_us_numbers(string? phone, string? display)
    {
        Assert.Equal(display, new PlatformContactInfo(null, phone, null).PhoneDisplay);
    }

    [Fact]
    public void Single_line_address_joins_every_part()
    {
        var address = new PlatformPostalAddress("7901 4th St N", "Suite 300", "St. Petersburg", "FL", "33702", "US");

        Assert.Equal("7901 4th St N, Suite 300, St. Petersburg, FL 33702, US", address.SingleLine);
    }

    [Fact]
    public void The_event_handler_applies_the_contact()
    {
        var provider = new PlatformSettingsProvider(Options.Create(new PlatformSettingsOptions()));

        PlatformSettingsChangedHandler.Handle(
            new PlatformSettingsChangedIntegrationEvent
            {
                Version = 2,
                BrandName = "TaxOffix",
                LegalName = "TaxOffix LLC",
                BaseDomain = "taxoffix.io",
                ApiHost = "api.taxoffix.io",
                SupportEmail = "support@taxoffix.io",
                BillingEmail = "sales@taxoffix.io",
                ContactEmail = "info@taxoffix.io",
                Phone = "+17282150020",
                AddressLine1 = "7901 4th St N",
                AddressLine2 = "Suite 300",
                City = "St. Petersburg",
                State = "FL",
                PostalCode = "33702",
                Country = "US",
                ChangedAtUtc = DateTime.UtcNow,
            },
            provider,
            NullLogger<PlatformSettingsProvider>.Instance
        );

        var contact = provider.Current.Contact;
        Assert.Equal("info@taxoffix.io", contact.ContactEmail);
        Assert.Equal("(728) 215-0020", contact.PhoneDisplay);
        Assert.Equal("33702", contact.Address!.PostalCode);
    }

    [Fact]
    public void An_event_without_contact_leaves_it_empty()
    {
        var provider = new PlatformSettingsProvider(Options.Create(new PlatformSettingsOptions()));

        PlatformSettingsChangedHandler.Handle(
            new PlatformSettingsChangedIntegrationEvent
            {
                Version = 2,
                BrandName = "TaxOffix",
                LegalName = "TaxOffix LLC",
                BaseDomain = "taxoffix.io",
                ApiHost = "api.taxoffix.io",
                SupportEmail = "support@taxoffix.io",
                BillingEmail = "billing@taxoffix.io",
                ChangedAtUtc = DateTime.UtcNow,
            },
            provider,
            NullLogger<PlatformSettingsProvider>.Instance
        );

        Assert.Null(provider.Current.Contact.Phone);
        Assert.Null(provider.Current.Contact.Address);
    }

    [Fact]
    public async Task The_refresh_reads_the_contact_from_tenant()
    {
        var provider = new PlatformSettingsProvider(Options.Create(new PlatformSettingsOptions()));
        var service = new PlatformSettingsRefreshService(
            new StubFactory(
                """
                {"version":7,"brandName":"TaxOffix","legalName":"TaxOffix LLC","baseDomain":"taxoffix.io",
                 "apiHost":"api.taxoffix.io","supportEmail":"support@taxoffix.io","billingEmail":"sales@taxoffix.io",
                 "contactEmail":"info@taxoffix.io","phone":"+17282150020","phoneDisplay":"(728) 215-0020",
                 "address":{"line1":"7901 4th St N","line2":"Suite 300","city":"St. Petersburg","state":"FL",
                 "postalCode":"33702","country":"US","singleLine":"x"}}
                """
            ),
            provider,
            Options.Create(new PlatformSettingsOptions { TenantBaseUrl = "http://tenant-api:8080/" }),
            NullLogger<PlatformSettingsRefreshService>.Instance
        );

        await service.RefreshOnceAsync(CancellationToken.None);

        Assert.Equal("+17282150020", provider.Current.Contact.Phone);
        Assert.Equal("Suite 300", provider.Current.Contact.Address!.Line2);
    }

    private sealed class StubFactory(string body) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(body));

        private sealed class Handler(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
                Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json"),
                    }
                );
        }
    }
}
