using System.Text.RegularExpressions;

namespace TaxVision.Auth.Tests.Deploy;

public sealed partial class RedisPasswordDeployWiringTests
{
    // Redis guarda vales de sesión, el modo de autorización y la denylist: en producción va con contraseña.
    [Fact]
    public void Redis_requires_a_password_and_every_service_sends_it()
    {
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        Assert.Contains("\"--requirepass\", \"${REDIS_PASSWORD:?", compose);
        Assert.DoesNotMatch(RedisWithoutPassword(), compose);
        Assert.DoesNotContain("redis://redis:6379", compose);
    }

    [Fact]
    public void The_deploy_writes_the_redis_password_to_the_env_file()
    {
        Assert.Contains("REDIS_PASSWORD=${{ secrets.REDIS_PASSWORD }}", ReadRepoFile(".github/workflows/deploy.yml"));
    }

    [GeneratedRegex(@"ConnectionStrings__Redis: redis:6379\s*$", RegexOptions.Multiline)]
    private static partial Regex RedisWithoutPassword();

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
        throw new FileNotFoundException(relativePath);
    }
}
