using System.Globalization;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Persistence;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Email.Accounts;
using TaxVision.Notification.Domain.Emailing.Accounts;
using TaxVision.Notification.Infrastructure.Email.Campaign;
using Fields = TaxVision.Notification.Domain.Emailing.Accounts.PlatformEmailAccountFields;

namespace TaxVision.Notification.Infrastructure.Email.Accounts;

/// <summary>
/// Al arrancar copia a la BD lo que hoy está en las variables de entorno, solo si aún no hay fila: nunca pisa lo que
/// guardó la consola. Si algo falla, siguen las variables.
/// </summary>
public sealed class PlatformEmailAccountSeeder(
    IServiceScopeFactory scopes,
    IOptionsMonitor<CampaignEmailOptions> configured,
    IPlatformEmailSettingsInvalidator settings,
    TimeProvider clock,
    IHostApplicationLifetime lifetime,
    ILogger<PlatformEmailAccountSeeder> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    protected override Task ExecuteAsync(CancellationToken cancellationToken) => SeedAsync(cancellationToken);

    public async Task SeedAsync(CancellationToken ct)
    {
        foreach (var (code, values) in ConfiguredValues(configured.CurrentValue))
        {
            try
            {
                await SeedAccountAsync(code, values, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Dos réplicas a la vez: la segunda choca con el índice único y la fila ya está.
                logger.LogWarning(ex, "Email account {Account} could not be seeded from configuration.", code);
            }
        }

        settings.Invalidate();
    }

    private async Task SeedAccountAsync(string code, Dictionary<string, string?> values, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IPlatformEmailAccountRepository>();
        if (await accounts.GetAsync(code, ct) is not null)
            return;

        var account = PlatformEmailAccount.Configure(
            null,
            code,
            values,
            scope.ServiceProvider.GetRequiredService<ISecretProtector>().Protect,
            null,
            clock.GetUtcNow().UtcDateTime
        );
        if (account.IsFailure)
        {
            logger.LogWarning("Email account {Account} was not seeded: {Reason}", code, account.Error.Message);
            return;
        }

        await accounts.AddAsync(account.Value, ct);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
        logger.LogInformation("Seeded email account {Account} from configuration.", code);
    }

    /// <summary>Solo lo que tiene credenciales; de los dos transportes, el que está en uso.</summary>
    internal static IEnumerable<(string Code, Dictionary<string, string?> Values)> ConfiguredValues(
        CampaignEmailOptions options
    )
    {
        var useApi = PlatformCampaignEmailProvider.UsesApi(options);
        if (
            PlatformCampaignEmailProvider.IsKnown(options)
            && !string.IsNullOrWhiteSpace(useApi ? options.Api.ApiKey : options.Smtp.Password)
        )
        {
            var values = new Dictionary<string, string?>
            {
                [Fields.Transport] = useApi ? CampaignEmailTransports.Api : CampaignEmailTransports.Smtp,
                [Fields.FromAddress] = useApi ? options.Api.FromAddress : options.Smtp.FromAddress,
                [Fields.FromName] = useApi ? options.Api.FromName : options.Smtp.FromName,
                [Fields.MaxPerMinute] = Math.Max(0, options.MaxPerMinute).ToString(CultureInfo.InvariantCulture),
            };
            if (useApi)
                values[Fields.ApiKey] = options.Api.ApiKey;
            else
            {
                values[Fields.Host] = options.Smtp.Host;
                values[Fields.Port] = options.Smtp.Port.ToString(CultureInfo.InvariantCulture);
                values[Fields.UseTls] = options.Smtp.UseTls ? "true" : "false";
                values[Fields.Username] = options.Smtp.Username;
                values[Fields.Password] = options.Smtp.Password;
            }

            yield return (PlatformEmailAccountDefinitions.Campaigns, values);
        }

        if (!string.IsNullOrWhiteSpace(options.WebhookSecret))
            yield return (
                PlatformEmailAccountDefinitions.Smtp2GoWebhook,
                new Dictionary<string, string?> { [Fields.WebhookSecret] = options.WebhookSecret }
            );
    }
}
