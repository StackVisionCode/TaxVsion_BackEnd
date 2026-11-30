using BuildingBlocks.Common;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Abstractions;

/// <summary>Referencia mínima de un run para el barrido.</summary>
public sealed record StaleRunRef(Guid TenantId, Guid Id);

/// <summary>Unidades Push de un run que se intentaron y las que fallaron por token inválido (señal automática).</summary>
public sealed record PushTokenOutcomes(int Attempted, int Invalid);

public interface ICampaignRunRepository
{
    /// <summary>Carga un run con sus unidades (recipients) por <c>(TenantId, Id)</c>.</summary>
    Task<CampaignRun?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default);

    /// <summary>Raíz del run y solo la unidad del resultado: aplicar un resultado no depende del tamaño del run.
    /// Sin esa unidad, el run llega sin unidades y el dominio responde que no la encontró.</summary>
    Task<CampaignRun?> GetForResultAsync(Guid tenantId, Guid runId, string dispatchId, CancellationToken ct = default);

    /// <summary>Igual, buscando el run por el <c>DispatchId</c> — DLR de SMS (seam <c>SourceContext</c>).</summary>
    Task<CampaignRun?> GetForDispatchResultAsync(Guid tenantId, string dispatchId, CancellationToken ct = default);

    /// <summary>Igual, por el <c>RecipientId</c> — DLR de Email (seam <c>CampaignId</c> de Postmaster = RecipientId).</summary>
    Task<CampaignRun?> GetForRecipientResultAsync(Guid tenantId, Guid recipientId, CancellationToken ct = default);

    Task<PagedResult<CampaignRun>> ListByCampaignAsync(
        Guid tenantId,
        Guid campaignId,
        int page,
        int size,
        CancellationToken ct = default
    );

    /// <summary>Últimos <paramref name="take"/> runs de la oficina (más nuevo primero) sin destinatarios, con el
    /// próximo disparo Active desde <paramref name="nowUtc"/>, general y por campaña.</summary>
    Task<RecentCampaignRunsResponse> ListRecentAsync(
        Guid tenantId,
        int take,
        DateTime nowUtc,
        CancellationToken ct = default
    );

    Task AddAsync(CampaignRun run, CancellationToken ct = default);

    /// <summary>Runs en <c>Dispatching</c> creados antes de <paramref name="createdBeforeUtc"/> (todos los tenants), para el barrido.</summary>
    Task<IReadOnlyList<StaleRunRef>> ListStaleDispatchingAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    );

    /// <summary>Runs en <c>Created</c> creados antes de <paramref name="createdBeforeUtc"/> (todos los tenants).</summary>
    Task<IReadOnlyList<StaleRunRef>> ListCreatedBeforeAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    );

    Task<bool> ExistsAsync(Guid tenantId, Guid runId, CancellationToken ct = default);

    /// <summary>Agendado que disparó el run, sin cargar sus unidades. Null si fue manual o no existe.</summary>
    Task<Guid?> GetScheduleIdAsync(Guid tenantId, Guid runId, CancellationToken ct = default);

    /// <summary>
    /// CMP-016: pone en fila las aperturas con Push o In-App de la oficina hasta el fin de la transacción del handler,
    /// para que dos aperturas a la vez no pasen las dos el tope de concurrencia.
    /// </summary>
    Task LockFreeChannelOpeningsAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Runs abiertos (<c>Created</c> o <c>Dispatching</c>) de la oficina con alguna unidad Push o In-App que sale.</summary>
    Task<int> CountOpenFreeChannelRunsAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Envíos por cliente de <paramref name="channel"/> en la ventana (fecha del run): unidades aceptadas o entregadas
    /// de runs cerrados y unidades que van a salir de runs abiertos. Solo los clientes con algún envío.
    /// </summary>
    Task<IReadOnlyDictionary<string, RecipientSendCount>> CountRecentSendsAsync(
        Guid tenantId,
        CampaignChannel channel,
        IReadOnlyCollection<string> contactRefs,
        FrequencyWindow window,
        CancellationToken ct = default
    );

    Task<PushTokenOutcomes> CountPushTokenOutcomesAsync(Guid tenantId, Guid runId, CancellationToken ct = default);

    /// <summary>CMP-014: unidades Push e In-App aceptadas (o entregadas) del run, por canal. Lo que consume la cuota.</summary>
    Task<IReadOnlyDictionary<CampaignChannel, int>> CountAcceptedFreeChannelUnitsAsync(
        Guid tenantId,
        Guid runId,
        CancellationToken ct = default
    );
}
