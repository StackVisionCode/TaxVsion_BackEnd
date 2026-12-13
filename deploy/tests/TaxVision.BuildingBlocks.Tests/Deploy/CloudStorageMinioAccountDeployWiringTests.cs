using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// SP-14 (D-49, D-85): CloudStorage entra en MinIO con su propia cuenta (<c>cloudstorage-worker</c>), limitada a
/// sus cuatro buckets, como los demás servicios. La cuenta la crea <c>minio-provision</c> en cada deploy y la
/// contraseña vive en <c>production-extra</c>.
/// </summary>
public sealed class CloudStorageMinioAccountDeployWiringTests
{
    // Los buckets de CloudStorageOptions (MainBucket, TempBucket, QuarantineBucket, HeldBucket).
    private static readonly string[] CloudStorageBuckets =
    [
        "taxvision-storage",
        "taxvision-temp",
        "taxvision-quarantine",
        "taxvision-held",
    ];

    [Fact]
    public void CloudStorage_never_uses_the_minio_root_credentials()
    {
        var block = ServiceBlock(ReadRepoFile("deploy/docker/docker-compose.yml"), "cloudstorage-api");

        Assert.DoesNotContain("${MINIO_ROOT_USER", block, StringComparison.Ordinal);
        Assert.DoesNotContain("${MINIO_ROOT_PASSWORD", block, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^      Minio__AccessKey: cloudstorage-worker$", block);
        Assert.Contains(
            "Minio__SecretKey: ${CLOUDSTORAGE_MINIO_SECRET:?Set CLOUDSTORAGE_MINIO_SECRET in .env}",
            block,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Minio_provision_creates_the_cloudstorage_account()
    {
        var provision = ServiceBlock(ReadRepoFile("deploy/docker/docker-compose.yml"), "minio-provision");
        var script = ReadRepoFile("deploy/docker/minio/provision-service-accounts.sh");

        Assert.Contains(
            "CLOUDSTORAGE_MINIO_SECRET: ${CLOUDSTORAGE_MINIO_SECRET:?Set CLOUDSTORAGE_MINIO_SECRET in .env}",
            provision,
            StringComparison.Ordinal
        );
        Assert.Matches(
            @"provision ""cloudstorage"" ""cloudstorage-worker"" ""\$\{CLOUDSTORAGE_MINIO_SECRET:\?[^}]*\}"" \\\s*\n\s*""\$\(dirname ""\$0""\)/policies/cloudstorage-source\.json""",
            script.Replace("\r\n", "\n")
        );
    }

    [Fact]
    public void The_cloudstorage_policy_only_reaches_its_own_buckets()
    {
        using var policy = JsonDocument.Parse(ReadRepoFile("deploy/docker/minio/policies/cloudstorage-source.json"));

        var allowed = CloudStorageBuckets.SelectMany(bucket => new[] { Arn(bucket), Arn(bucket) + "/*" }).ToHashSet();
        var offenders = new List<string>();
        foreach (var statement in policy.RootElement.GetProperty("Statement").EnumerateArray())
        {
            var actions = statement.GetProperty("Action").EnumerateArray().Select(a => a.GetString()!).ToList();
            var resources = statement.GetProperty("Resource").EnumerateArray().Select(r => r.GetString()!).ToList();

            // Lo único que toca "*" es listar buckets y su región: el SDK lo pide y no da acceso a objetos.
            if (resources.Contains("arn:aws:s3:::*"))
            {
                offenders.AddRange(actions.Where(a => a is not ("s3:ListAllMyBuckets" or "s3:GetBucketLocation")));
                continue;
            }

            offenders.AddRange(resources.Where(resource => !allowed.Contains(resource)));
        }

        Assert.True(
            offenders.Count == 0,
            "La política de CloudStorage sale de sus buckets: " + string.Join(", ", offenders)
        );
    }

    // La contraseña la escribe el job deploy: ver ProductionExtraSecretsDeployTests.

    private static string Arn(string bucket) => "arn:aws:s3:::" + bucket;

    private static string ServiceBlock(string compose, string service)
    {
        var lines = compose.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, line => line == $"  {service}:");
        Assert.True(start >= 0, $"No se encontró el servicio {service} en el compose.");
        var block = lines.Skip(start + 1).TakeWhile(line => !Regex.IsMatch(line, @"^ {0,2}[a-z0-9-]+:\s*$"));
        return string.Join('\n', block);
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
