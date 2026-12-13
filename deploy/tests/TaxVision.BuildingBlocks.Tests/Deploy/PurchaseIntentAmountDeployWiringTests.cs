using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// PW-01 (D-47, D-85): PaymentApp rechaza por defecto una compra sin la firma del monto. Los seis caminos que
/// crean un purchase intent (Subscription y Wallet) ya firman; el secret en "false" queda solo como reversa.
/// </summary>
public sealed class PurchaseIntentAmountDeployWiringTests
{
    [Fact]
    public void PaymentApp_rejects_unsigned_purchase_intents_by_default()
    {
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        Assert.Contains(
            "PurchaseIntentAmountSignature__RejectUnsigned: ${PURCHASE_INTENT_AMOUNT_SIGNATURE_REJECT_UNSIGNED:-true}",
            compose,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            "PURCHASE_INTENT_AMOUNT_SIGNATURE_REJECT_UNSIGNED:-false",
            compose,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("PURCHASE_INTENT_AMOUNT_SIGNATURE_SECRET")]
    [InlineData("PURCHASE_INTENT_AMOUNT_SIGNATURE_REJECT_UNSIGNED")]
    public void The_signature_settings_are_passed_by_the_deploy_workflow(string variable)
    {
        var workflow = ReadRepoFile(".github/workflows/deploy.yml");

        Assert.Contains($"{variable}=${{{{ secrets.{variable} }}}}", workflow, StringComparison.Ordinal);
    }

    private static string ReadRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = dir.Parent;
        }

        throw new FileNotFoundException(
            $"Could not locate '{relativePath}' walking up from {AppContext.BaseDirectory}."
        );
    }
}
