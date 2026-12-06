namespace TaxVision.Connectors.Api.Options;

/// <summary>
/// Connectors no funciona sin Redis (locks entre réplicas, topes de envío, estado del OAuth y corridas de los jobs).
/// Se valida al arrancar para que un entorno sin la cadena falle con un mensaje claro y no más adelante.
/// </summary>
public static class ConnectorsRedisConfiguration
{
    public const string Key = "ConnectionStrings:Redis";

    public static string Require(IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(connection))
            return connection;

        throw new InvalidOperationException(
            $"Connectors requires Redis: set {Key} (environment variable ConnectionStrings__Redis, or user-secrets in "
                + "development). It holds the distributed locks, the send rate limits, the OAuth connect state and "
                + "the job runs."
        );
    }
}
