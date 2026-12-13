using System.Text.RegularExpressions;

namespace TaxVision.CloudStorage.Tests.Deploy;

/// <summary>
/// D-84 (SP-15): contrato entre compose y workflow del cifrado en reposo de MinIO. La clave KMS sale del environment
/// production-extra y solo se escribe si existe: con la variable vacía MinIO no arranca.
/// </summary>
public sealed class MinioEncryptionDeployWiringTests
{
    [Fact]
    public void MinIO_takes_the_KMS_key_only_when_the_env_file_has_it()
    {
        var block = ServiceBlock(ReadRepoFile("deploy/docker/docker-compose.yml"), "minio");

        Assert.Matches(new Regex(@"^      MINIO_KMS_SECRET_KEY:\s*$", RegexOptions.Multiline), block);
        Assert.DoesNotContain("MINIO_KMS_SECRET_KEY: $", block, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudStorage_turns_encryption_on_and_the_backfill_starts_as_a_simulation()
    {
        var block = ServiceBlock(ReadRepoFile("deploy/docker/docker-compose.yml"), "cloudstorage-api");

        Assert.Contains("Minio__EncryptAtRest: ${CLOUDSTORAGE_MINIO_ENCRYPT_AT_REST:-true}", block);
        Assert.Contains(
            "CloudStorage__EncryptionBackfill__DryRun: ${CLOUDSTORAGE_ENCRYPTION_BACKFILL_DRY_RUN:-true}",
            block
        );
    }

    [Fact]
    public void The_deploy_job_writes_the_KMS_key_from_production_extra_only_when_it_exists()
    {
        var workflow = ReadRepoFile(".github/workflows/deploy.yml").Replace("\r\n", "\n");
        var deployJob = workflow[workflow.IndexOf("\n  deploy:\n", StringComparison.Ordinal)..];
        var stageJob = workflow[..workflow.IndexOf("\n  deploy:\n", StringComparison.Ordinal)];

        Assert.Contains("environment: production-extra", deployJob);
        Assert.Contains("MINIO_KMS_SECRET_KEY: ${{ secrets.MINIO_KMS_SECRET_KEY }}", deployJob);
        Assert.Contains("if [ -n \"$MINIO_KMS_SECRET_KEY\" ]; then", deployJob);
        Assert.Contains("printf 'MINIO_KMS_SECRET_KEY=%s\\n' \"$MINIO_KMS_SECRET_KEY\" >> .env", deployJob);
        Assert.DoesNotContain("MINIO_KMS_SECRET_KEY=${{", workflow);
        Assert.DoesNotContain("secrets.MINIO_KMS_SECRET_KEY", stageJob);
        Assert.Contains(
            "CLOUDSTORAGE_ENCRYPTION_BACKFILL_DRY_RUN=${{ secrets.CLOUDSTORAGE_ENCRYPTION_BACKFILL_DRY_RUN }}",
            deployJob
        );
    }

    private static string ServiceBlock(string compose, string service)
    {
        var lines = compose.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l == $"  {service}:");
        Assert.True(start >= 0, $"No se encontró el bloque del servicio '{service}'.");

        var end = Array.FindIndex(lines, start + 1, l => Regex.IsMatch(l, @"^  [a-z0-9-]+:\s*$"));
        return string.Join('\n', lines[start..(end < 0 ? lines.Length : end)]);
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
