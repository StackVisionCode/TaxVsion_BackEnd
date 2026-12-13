using TaxVision.Tasks.ClientForms.Domain.Participants;

namespace TaxVision.Tasks.ClientForms.Application.Participants.Abstractions;

public interface IFormParticipantRepository
{
    Task<FormParticipant?> GetAsync(Guid tenantId, Guid participantId, CancellationToken ct = default);
    Task<FormParticipant?> GetUnlinkedByEmailAsync(Guid tenantId, string email, CancellationToken ct = default);

    // Todos los participantes del email (vinculados o no): la misma persona puede tener varios.
    Task<IReadOnlyList<Guid>> ListIdsByEmailAsync(Guid tenantId, string email, CancellationToken ct = default);
    void Add(FormParticipant participant);

    // Suelta un alta que perdió la carrera contra el índice único, para volver a leer la ganadora.
    void Untrack(FormParticipant participant);
}

public interface IFormIntakeLinkRepository
{
    Task<FormIntakeLink?> GetAsync(Guid tenantId, Guid linkId, CancellationToken ct = default);

    /// <summary>
    /// TSK-6: toma un cupo del día de forma atómica; false si ya no quedan. Corre en la transacción de quien llama:
    /// si esa transacción se revierte, el cupo vuelve.
    /// </summary>
    Task<bool> TryConsumeDailyIntakeAsync(
        Guid tenantId,
        DateTime nowUtc,
        int maxPerDay,
        CancellationToken ct = default
    );

    Task<FormIntakeLink?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default);
    Task<IReadOnlyList<FormIntakeLink>> ListAsync(Guid tenantId, CancellationToken ct = default);

    // Enlaces no revocados de este responsable, rastreados: el retiro del empleado los reasigna o pausa.
    Task<IReadOnlyList<FormIntakeLink>> ListNotRevokedByResponsibleAsync(
        Guid tenantId,
        Guid responsibleUserId,
        CancellationToken ct = default
    );

    Task<int> CountNotRevokedByResponsibleAsync(Guid tenantId, Guid responsibleUserId, CancellationToken ct = default);
    void Add(FormIntakeLink link);
}

public interface IFormAccessGrantRepository
{
    Task<FormAccessGrant?> GetByRequestAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);
    Task<FormAccessGrant?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default);
    void Add(FormAccessGrant grant);
}

public interface IFormAccessChallengeRepository
{
    Task<FormAccessChallenge?> GetAsync(Guid tenantId, Guid challengeId, CancellationToken ct = default);
    Task<FormAccessChallenge?> GetLatestAsync(
        Guid tenantId,
        Guid? grantId,
        Guid? intakeLinkId,
        IReadOnlyCollection<string> emailLookupHashes,
        CancellationToken ct = default
    );
    Task<int> CountIssuedAsync(
        Guid tenantId,
        IReadOnlyCollection<string> emailLookupHashes,
        DateTime sinceUtc,
        CancellationToken ct = default
    );
    Task<int> CountTenantIssuedAsync(Guid tenantId, DateTime sinceUtc, CancellationToken ct = default);
    Task<bool> HasActiveBlockAsync(
        Guid tenantId,
        Guid? grantId,
        Guid? intakeLinkId,
        IReadOnlyCollection<string> emailLookupHashes,
        DateTime nowUtc,
        CancellationToken ct = default
    );
    void Add(FormAccessChallenge challenge);
}

public interface IFormAccessSessionRepository
{
    Task<FormAccessSession?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default);
    Task<IReadOnlyList<FormAccessSession>> ListNotRevokedByRequestAsync(
        Guid tenantId,
        Guid requestId,
        CancellationToken ct = default
    );
    void Add(FormAccessSession session);
}

/// <summary>D-54: valores de plataforma de los enlaces de captación (una fila; sin fila rigen los iniciales).</summary>
public interface IIntakeLinkDefaultsRepository
{
    Task<IntakeLinkDefaults?> GetAsync(CancellationToken ct = default);

    void Add(IntakeLinkDefaults defaults);
}
