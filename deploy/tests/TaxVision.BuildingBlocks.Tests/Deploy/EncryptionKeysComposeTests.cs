using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// D-111: cada servicio cifra con su clave propia; la vieja queda como anterior para leer lo que ya estaba cifrado.
/// </summary>
public sealed class EncryptionKeysComposeTests
{
    [Theory]
    [InlineData("tenant-api", "TENANT_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("auth-api", "AUTH_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("customer-api", "CUSTOMER_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("notification-api", "NOTIFICATION_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("postmaster-api", "POSTMASTER_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("connectors-api", "CONNECTORS_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("connectors-mailbox-listener", "CONNECTORS_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("calendar-api", "CALENDAR_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("tasks-api", "TASKS_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("cloudstorage-api", "CLOUDSTORAGE_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("signature-api", "SIGNATURE_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("payment-client-api", "PAYMENTCLIENT_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("documents-api", "DOCUMENTS_ENCRYPTION_KEY", "ENCRYPTION_MASTER_KEY")]
    [InlineData("sms-api", "SMS_ENCRYPTION_KEY", "PROVIDER_SECRETS_MASTER_KEY")]
    [InlineData("payment-app-api", "PAYMENTAPP_ENCRYPTION_KEY", "PROVIDER_SECRETS_MASTER_KEY")]
    public void Service_uses_its_own_key_and_keeps_the_old_one_as_previous(string service, string key, string previous)
    {
        var block = ServiceBlock(service);

        Assert.Contains($"Encryption__MasterKey: ${{{key}:?Set {key}}}", block);
        Assert.Contains("Encryption__MasterKeyVersion: \"2\"", block);
        Assert.Contains($"Encryption__PreviousMasterKey: ${{{previous}:?Set {previous}}}", block);
        Assert.Contains("Encryption__PreviousMasterKeyVersion: \"1\"", block);
        Assert.Single(Regex.Matches(block, "Encryption__MasterKey:"));
    }

    [Theory]
    [InlineData("auth-api")]
    [InlineData("calendar-api")]
    [InlineData("cloudstorage-api")]
    [InlineData("customer-api")]
    [InlineData("documents-api")]
    [InlineData("notification-api")]
    [InlineData("signature-api")]
    [InlineData("tasks-api")]
    public void Service_shares_the_transport_key(string service)
    {
        var block = ServiceBlock(service);

        Assert.Contains(
            "Encryption__Transport__MasterKey: ${ENCRYPTION_TRANSPORT_KEY:?Set ENCRYPTION_TRANSPORT_KEY}",
            block
        );
        Assert.Contains("Encryption__Transport__MasterKeyVersion: \"2\"", block);
        Assert.Contains(
            "Encryption__Transport__PreviousMasterKey: ${ENCRYPTION_MASTER_KEY:?Set ENCRYPTION_MASTER_KEY}",
            block
        );
        Assert.Contains("Encryption__Transport__PreviousMasterKeyVersion: \"1\"", block);
    }

    [Fact]
    public void Inventory_gets_its_first_key_without_a_previous_one()
    {
        var block = ServiceBlock("inventory-api");

        Assert.Contains("Encryption__MasterKey: ${INVENTORY_ENCRYPTION_KEY:?Set INVENTORY_ENCRYPTION_KEY}", block);
        Assert.Contains("Encryption__MasterKeyVersion: \"1\"", block);
        Assert.DoesNotContain("PreviousMasterKey", block);
    }

    [Theory]
    [InlineData("communication-api")]
    [InlineData("communication-transcript-worker")]
    public void Communication_gets_the_voice_note_key(string service)
    {
        Assert.Contains(
            "COMMUNICATION_TRANSCRIPT_TEXT_KEY: ${COMMUNICATION_TRANSCRIPT_TEXT_KEY:?Set COMMUNICATION_TRANSCRIPT_TEXT_KEY}",
            ServiceBlock(service)
        );
    }

    private static string ServiceBlock(string service)
    {
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml").ReplaceLineEndings("\n");
        var start = compose.IndexOf($"\n  {service}:\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"Service {service} not found in docker-compose.yml");
        var next = Regex.Match(compose[(start + 1)..], @"\n  [a-z0-9-]+:\n");
        return next.Success ? compose.Substring(start, next.Index + 1) : compose[start..];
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

        throw new FileNotFoundException($"Could not locate '{relativePath}'.");
    }
}
