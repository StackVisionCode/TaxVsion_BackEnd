using BuildingBlocks.PurchaseIntentAmount;

namespace TaxVision.PaymentApp.Tests.PurchaseIntentAmount;

/// <summary>PW-01 (D-85): antes de rechazar las compras sin firma, cada tipo de purchase intent que PaymentApp
/// verifica tiene que tener quien lo firme fuera de PaymentApp (Subscription o Wallet). Si aparece un tipo nuevo
/// sin firmante, con RejectUnsigned encendido esa compra fallaría siempre.</summary>
public sealed class PurchaseIntentAmountSigningCoverageTests
{
    [Fact]
    public void Every_purchase_intent_kind_is_signed_by_its_caller_and_verified_by_PaymentApp()
    {
        var services = Path.Combine(RepoRoot(), "src", "Services");
        var sources = Directory
            .EnumerateFiles(services, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .Where(path => !path.Contains("Generated", StringComparison.Ordinal))
            .Select(path => (Path: path, Text: File.ReadAllText(path)))
            .ToList();
        var paymentApp = Path.Combine(services, "PaymentApp") + Path.DirectorySeparatorChar;

        var missing = new List<string>();
        foreach (var kind in Enum.GetNames<PurchaseIntentKind>())
        {
            var token = "PurchaseIntentKind." + kind;
            var signed = sources.Any(s =>
                !s.Path.StartsWith(paymentApp, StringComparison.OrdinalIgnoreCase)
                && s.Text.Contains("amountSigner.Sign(", StringComparison.Ordinal)
                && s.Text.Contains(token, StringComparison.Ordinal)
            );
            var verified = sources.Any(s =>
                s.Path.StartsWith(paymentApp, StringComparison.OrdinalIgnoreCase)
                && s.Text.Contains("intentVerifier.Verify(", StringComparison.Ordinal)
                && s.Text.Contains(token, StringComparison.Ordinal)
            );
            if (!signed)
                missing.Add($"{kind}: nadie lo firma");
            if (!verified)
                missing.Add($"{kind}: PaymentApp no lo verifica");
        }

        Assert.True(missing.Count == 0, string.Join("; ", missing));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("TaxVision.slnx");
    }
}
