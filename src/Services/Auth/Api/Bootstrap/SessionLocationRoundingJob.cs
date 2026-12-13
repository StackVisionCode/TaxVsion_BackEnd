using BuildingBlocks.Infrastructure.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>D-113 (PB-16): opciones del job que redondea la ubicación de las sesiones viejas (<c>Auth:SessionLocationRounding</c>).</summary>
public sealed class SessionLocationRoundingOptions
{
    public const string SectionName = "Auth:SessionLocationRounding";

    public bool Enabled { get; set; } = true;

    /// <summary>Simulación: solo cuenta y lo escribe en el log, sin cambiar nada. Lo apaga el dueño.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Sesiones por lote.</summary>
    public int BatchSize { get; set; } = 200;
}

/// <summary>Resultado de una vuelta: sesiones por redondear, redondeadas y fallidas.</summary>
public sealed record SessionLocationRoundingRun(bool DryRun, int Pending, int Rounded, int Failed);

/// <summary>
/// D-113 (PB-16): al arrancar, redondea con la regla de D-58 (1 decimal, ~11 km) las coordenadas de las sesiones
/// guardadas antes. Solo toca latitud y longitud. Por lotes, una sesión por transacción; lo ya redondeado no vuelve
/// a entrar, así que repetirlo no cambia nada.
/// </summary>
public sealed class SessionLocationRoundingJob(
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    IOptions<SessionLocationRoundingOptions> options,
    ILogger<SessionLocationRoundingJob> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (settings.Enabled)
            await RunAsync(settings.DryRun, cancellationToken);
    }

    public async Task<SessionLocationRoundingRun> RunAsync(bool dryRun, CancellationToken ct)
    {
        var batchSize = Math.Clamp(options.Value.BatchSize, 1, 1000);
        var (skip, pending, rounded, failed) = (0, 0, 0, 0);
        while (!ct.IsCancellationRequested)
        {
            List<Guid> due;
            int read;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
                // IgnoreQueryFilters: job de arranque que recorre las sesiones de todas las oficinas.
                var batch = await db
                    .UserSessions.IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(s =>
                        (
                            s.Location!.Latitude != null
                            && s.Location.Latitude != Math.Round(s.Location.Latitude.Value, 1)
                        )
                        || (
                            s.Location!.Longitude != null
                            && s.Location.Longitude != Math.Round(s.Location.Longitude.Value, 1)
                        )
                    )
                    .OrderBy(s => s.Id)
                    .Skip(skip)
                    .Take(batchSize)
                    .Select(s => new
                    {
                        s.Id,
                        s.Location!.Latitude,
                        s.Location.Longitude,
                    })
                    .ToListAsync(ct);
                read = batch.Count;
                // La regla que manda es la del dominio; el filtro en SQL solo acota.
                due =
                [
                    .. batch
                        .Where(s =>
                            SessionLocation.RoundCoordinate(s.Latitude) != s.Latitude
                            || SessionLocation.RoundCoordinate(s.Longitude) != s.Longitude
                        )
                        .Select(s => s.Id),
                ];
            }
            if (read == 0)
                break;

            pending += due.Count;
            var done = 0;
            if (!dryRun)
                foreach (var sessionId in due)
                {
                    try
                    {
                        if (await RoundAsync(sessionId, ct))
                            done++;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        failed++;
                        logger.LogError(ex, "Session location rounding failed for session {SessionId}.", sessionId);
                    }
                }
            rounded += done;
            // Las redondeadas salen del filtro; las demás se saltan en la siguiente página.
            skip += read - done;
            if (read < batchSize)
                break;
        }

        logger.LogInformation(
            "Session location rounding {Mode}: {Pending} sessions with old coordinates, {Rounded} rounded, {Failed} failed.",
            dryRun ? "dry run" : "run",
            pending,
            rounded,
            failed
        );
        return new SessionLocationRoundingRun(dryRun, pending, rounded, failed);
    }

    // Una sesión por transacción.
    private async Task<bool> RoundAsync(Guid sessionId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        // IgnoreQueryFilters: la sesión viene del lote de todas las oficinas; se busca por su id.
        var session = await db.UserSessions.IgnoreQueryFilters().SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null || !session.RoundLocation())
            return false;
        await db.SaveChangesAsync(ct);
        return true;
    }
}
