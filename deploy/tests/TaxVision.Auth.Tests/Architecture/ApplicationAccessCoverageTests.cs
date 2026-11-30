namespace TaxVision.Auth.Tests.Architecture;

/// <summary>
/// 03 §7.3: todo punto que mira la facturación al emitir o renovar una sesión mira también el derecho a la
/// aplicación. Una rama nueva que llame a <c>BillingAccessPolicy</c> sin la puerta nueva rompe esta prueba.
/// </summary>
public sealed class ApplicationAccessCoverageTests
{
    private const string BillingCall = "BillingAccessPolicy.IsBlockedForBilling(";
    private const string ApplicationGate = "ApplicationAccessGate";

    [Fact]
    public void Every_billing_check_also_checks_the_application()
    {
        var applicationDir = Path.GetDirectoryName(
            HandlerSourceLocator.FindRepoFile("src/Services/Auth/Application/Common/BillingAccessPolicy.cs")
        )!;
        var root = Directory.GetParent(applicationDir)!.FullName;

        var billingPoints = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(path => File.ReadAllText(path).Contains(BillingCall, StringComparison.Ordinal))
            .ToList();

        Assert.True(
            billingPoints.Count >= 7,
            $"Se esperaban al menos 7 puntos de facturación; hay {billingPoints.Count}."
        );
        var uncovered = billingPoints
            .Where(path => !File.ReadAllText(path).Contains(ApplicationGate, StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        Assert.True(uncovered.Count == 0, "Sin la puerta del acceso por aplicación: " + string.Join(", ", uncovered));
    }
}
