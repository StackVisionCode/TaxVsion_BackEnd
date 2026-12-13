using BuildingBlocks.PurchaseIntentAmount;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace TaxVision.PaymentApp.Tests.PurchaseIntentAmount;

/// <summary>PW-01 (D-85): con la configuración de PaymentApp, una compra sin la firma del monto se rechaza.
/// Los seis caminos que crean un purchase intent firman (ver <see cref="PurchaseIntentAmountSigningCoverageTests"/>).</summary>
public sealed class PurchaseIntentAmountStrictModeTests
{
    [Fact]
    public void PaymentApp_settings_reject_an_unsigned_purchase()
    {
        var options = new PurchaseIntentAmountSignatureOptions { Secret = "secret-for-the-test-32-bytes-long!!" };
        PaymentAppSettings().GetSection(PurchaseIntentAmountSignatureOptions.SectionName).Bind(options);
        var verifier = new HmacPurchaseIntentAmountVerifier(
            new StaticOptionsMonitor<PurchaseIntentAmountSignatureOptions>(options),
            TimeProvider.System,
            NullLogger<HmacPurchaseIntentAmountVerifier>.Instance
        );

        var result = verifier.Verify(
            new PurchaseIntentAmountInput(Guid.NewGuid(), PurchaseIntentKind.WalletTopUp, Guid.NewGuid(), 5000, "USD"),
            signature: null
        );

        Assert.True(result.IsFailure);
        Assert.Equal("PurchaseIntent.AmountSignature.Missing", result.Error.Code);
    }

    private static IConfiguration PaymentAppSettings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "src",
                "Services",
                "PaymentApp",
                "TaxVision.PaymentApp.Api",
                "appsettings.json"
            );
            if (File.Exists(candidate))
                return new ConfigurationBuilder().AddJsonFile(candidate).Build();
            dir = dir.Parent;
        }

        throw new FileNotFoundException("src/Services/PaymentApp/TaxVision.PaymentApp.Api/appsettings.json");
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; } = value;

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
