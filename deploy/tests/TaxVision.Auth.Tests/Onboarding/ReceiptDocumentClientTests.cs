using System.Net;
using System.Text.Json;
using BuildingBlocks.Contracts.Discounts;
using BuildingBlocks.Infrastructure.Resilience;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Onboarding.Infrastructure.HttpClients;

namespace TaxVision.Auth.Tests.Onboarding;

// H1: cada descuento del alta viaja a Documents con su etiqueta en inglés (respaldo) y sus datos.
public sealed class ReceiptDocumentClientTests
{
    [Fact]
    public async Task Each_discount_travels_with_its_terms()
    {
        var handler = new CapturingHandler();
        var request = new RequestReceiptGenerationRequest(
            Guid.NewGuid(),
            "Ada",
            "Lovelace",
            "ada@example.com",
            "Enterprise",
            8_920,
            "USD",
            new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc),
            "4242",
            null,
            "idem-1",
            "corr-1",
            GrossAmountCents: 12_900,
            Discounts:
            [
                new OnboardingReceiptDiscount(
                    "Promo code SPRI...NG20",
                    2_580,
                    new ChargeDiscountTerms(ChargeDiscountTerms.PromoCode, "SPRI...NG20")
                ),
                new OnboardingReceiptDiscount("Referral discount", 500),
            ],
            Language: "es"
        );

        var result = await NewClient(handler).RequestReceiptGenerationAsync(request);

        Assert.True(result.IsSuccess);
        using var body = JsonDocument.Parse(handler.Body!);
        var discounts = body.RootElement.GetProperty("receipt").GetProperty("discounts");
        var promo = discounts[0];
        Assert.Equal("Promo code SPRI...NG20", promo.GetProperty("label").GetString());
        Assert.Equal("PromoCode", promo.GetProperty("terms").GetProperty("kind").GetString());
        Assert.Equal("SPRI...NG20", promo.GetProperty("terms").GetProperty("codeDisplay").GetString());
        Assert.Equal(JsonValueKind.Null, discounts[1].GetProperty("terms").ValueKind);
    }

    private static ReceiptDocumentClient NewClient(CapturingHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://documents.test/") };
        var scopes = new ServiceCollection()
            .AddSingleton<IJwtTokenGenerator, DummyTokenGenerator>()
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        return new ReceiptDocumentClient(
            http,
            new ServiceTokenCache(scopes),
            new HttpResiliencePipelineRegistry(),
            NullLogger<ReceiptDocumentClient>.Instance
        );
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }

    private sealed class DummyTokenGenerator : IJwtTokenGenerator
    {
        public AccessToken GenerateScopedServiceToken(
            Guid tenantId,
            string clientId,
            IReadOnlyCollection<string> permissions,
            IReadOnlyCollection<string> scopes,
            string audience,
            int lifetimeMinutes
        ) => new("dummy", 300);

        public AccessToken GenerateServiceToken(
            Guid tenantId,
            string clientId,
            IReadOnlyCollection<string> permissions,
            int lifetimeMinutes
        ) => new("dummy", 300);

        public AccessToken Generate(
            User user,
            string effectiveTimeZoneId,
            Guid sessionId,
            IReadOnlyCollection<string> roles,
            IReadOnlyCollection<string> authMethods,
            SessionSurface surface = SessionSurface.Workspace,
            DateTime? reauthenticatedAtUtc = null,
            bool mfaEnrollmentOnly = false,
            bool passwordChangeOnly = false,
            bool operatorAttestationOnly = false,
            bool tenantExportOnly = false,
            bool blockedOfficeExport = false,
            bool blockedOffice = false,
            bool exportReleased = false
        ) => throw new NotSupportedException();

        public AccessToken GenerateTenantRegistrationTicket(string slug, string email, DateTime expiresAtUtc) =>
            throw new NotSupportedException();
    }
}
