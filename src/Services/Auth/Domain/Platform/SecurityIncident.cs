using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Platform.Events;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>Oficina que el operador pide sumar al alcance. <see cref="Kind"/> es null si la oficina no existe.</summary>
public sealed record AffectedOfficeInput(
    Guid TenantId,
    TenantKind? Kind,
    IReadOnlyDictionary<string, int>? AffectedByState,
    string? NoNoticeReason = null
);

/// <summary>
/// Incidente de seguridad (DV2-22, FTC Safeguards Rule). Guarda el alcance como conteos por oficina y estado, los
/// avisos hechos y el cierre. Open → Contained → Notifying → Closed; cerrado ya no cambia y no se borra. El aviso a la
/// FTC y su plazo se derivan, no se guardan. Es de la oficina de plataforma.
/// </summary>
public sealed class SecurityIncident : AggregateRoot
{
    public const int MinTitleLength = 5;
    public const int MaxTitleLength = 200;
    public const int MinSummaryLength = 20;
    public const int MaxSummaryLength = 2_000;
    public const int MaxOffices = 1_000;

    /// <summary>16 CFR 314.4(j): 500 o más personas con datos sin cifrar.</summary>
    public const int FtcThreshold = 500;

    /// <summary>16 CFR 314.4(j): a más tardar 30 días después del descubrimiento.</summary>
    public static readonly TimeSpan FtcWindow = TimeSpan.FromDays(30);

    private readonly List<SecurityIncidentOffice> _offices = [];
    private readonly List<SecurityIncidentNotice> _notices = [];

    private SecurityIncident() { }

    public string Title { get; private set; } = default!;
    public DateTime DiscoveredAtUtc { get; private set; }
    public SecurityIncidentSeverity Severity { get; private set; }
    public SecurityIncidentDataEncryption DataEncryption { get; private set; }
    public SecurityIncidentStatus Status { get; private set; }
    public string? ClosingSummary { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que cerró el incidente; evidencia.")]
    public Guid? ClosedByUserId { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que registró el incidente; evidencia.")]
    public Guid RecordedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public IReadOnlyList<SecurityIncidentOffice> Offices => _offices;
    public IReadOnlyList<SecurityIncidentNotice> Notices => _notices;

    public long TotalAffected => _offices.Sum(office => (long)office.AffectedByState.Total);

    public bool FtcNoticeRequired =>
        DataEncryption != SecurityIncidentDataEncryption.Encrypted && TotalAffected >= FtcThreshold;

    public DateTime FtcDeadlineUtc => DiscoveredAtUtc.Add(FtcWindow);

    /// <summary>Sigue abierto y la oficina está en el alcance (V2-F3-L02 lo pide para una concesión).</summary>
    public bool IsOpenForOffice(Guid officeTenantId) =>
        Status != SecurityIncidentStatus.Closed && _offices.Exists(office => office.OfficeTenantId == officeTenantId);

    public static Result<SecurityIncident> Record(
        string? title,
        DateTime discoveredAtUtc,
        SecurityIncidentSeverity severity,
        SecurityIncidentDataEncryption dataEncryption,
        Guid recordedByUserId,
        DateTime now
    )
    {
        var trimmed = title?.Trim() ?? string.Empty;
        if (trimmed.Length is < MinTitleLength or > MaxTitleLength)
            return Result.Failure<SecurityIncident>(SecurityIncidentErrors.InvalidTitle);
        var discovered = AsUtc(discoveredAtUtc);
        if (discovered > now)
            return Result.Failure<SecurityIncident>(SecurityIncidentErrors.DiscoveredInFuture);
        if (!Enum.IsDefined(severity))
            return Result.Failure<SecurityIncident>(SecurityIncidentErrors.InvalidSeverity);
        if (!Enum.IsDefined(dataEncryption))
            return Result.Failure<SecurityIncident>(SecurityIncidentErrors.InvalidEncryption);
        if (recordedByUserId == Guid.Empty)
            return Result.Failure<SecurityIncident>(SecurityIncidentErrors.ActorRequired);

        var incident = new SecurityIncident
        {
            Title = trimmed,
            DiscoveredAtUtc = discovered,
            Severity = severity,
            DataEncryption = dataEncryption,
            Status = SecurityIncidentStatus.Open,
            RecordedByUserId = recordedByUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        incident.SetTenant(PlatformTenant.Id);
        return Result.Success(incident);
    }

    /// <summary>Reemplaza el alcance. Una oficina ya avisada no sale; su fecha de aviso se conserva.</summary>
    public Result UpdateScope(IReadOnlyList<AffectedOfficeInput> offices, DateTime now)
    {
        if (Status == SecurityIncidentStatus.Closed)
            return Result.Failure(SecurityIncidentErrors.Closed);
        if (offices.Count > MaxOffices)
            return Result.Failure(SecurityIncidentErrors.TooManyOffices);

        var validated = new List<(Guid TenantId, AffectedCountByState Counts, string? NoNoticeReason)>();
        foreach (var office in offices)
        {
            if (office.Kind is null)
                return Result.Failure(SecurityIncidentErrors.OfficeNotFound);
            if (office.Kind != TenantKind.Customer || office.TenantId == PlatformTenant.Id)
                return Result.Failure(SecurityIncidentErrors.OfficeNotCustomer);
            if (validated.Exists(v => v.TenantId == office.TenantId))
                return Result.Failure(SecurityIncidentErrors.DuplicateOffice);
            var counts = AffectedCountByState.Create(office.AffectedByState);
            if (counts.IsFailure)
                return Result.Failure(counts.Error);
            string? noNoticeReason = null;
            if (!string.IsNullOrWhiteSpace(office.NoNoticeReason))
            {
                var reason = PlatformReason.Create(office.NoNoticeReason);
                if (reason.IsFailure)
                    return Result.Failure(SecurityIncidentErrors.InvalidNoNoticeReason);
                noNoticeReason = reason.Value.Value;
            }
            validated.Add((office.TenantId, counts.Value, noNoticeReason));
        }

        if (
            _offices.Exists(o =>
                o.NoticeRequestedAtUtc is not null && !validated.Exists(v => v.TenantId == o.OfficeTenantId)
            )
        )
            return Result.Failure(SecurityIncidentErrors.NotifiedOfficeCannotBeRemoved);
        if (Status == SecurityIncidentStatus.Notifying && validated.Count == 0)
            return Result.Failure(SecurityIncidentErrors.OfficesRequired);

        _offices.RemoveAll(o => !validated.Exists(v => v.TenantId == o.OfficeTenantId));
        foreach (var (tenantId, counts, noNoticeReason) in validated)
        {
            var existing = _offices.Find(o => o.OfficeTenantId == tenantId);
            if (existing is null)
                _offices.Add(SecurityIncidentOffice.Create(Id, tenantId, counts, noNoticeReason));
            else
                existing.Update(counts, noNoticeReason);
        }
        UpdatedAtUtc = now;
        return Result.Success();
    }

    /// <summary>Avanza un paso: Open → Contained → Notifying. Cerrar va por <see cref="Close"/>.</summary>
    public Result ChangeStatus(SecurityIncidentStatus target, DateTime now)
    {
        if (Status == SecurityIncidentStatus.Closed)
            return Result.Failure(SecurityIncidentErrors.Closed);
        var allowed =
            (Status, target)
            is
                (SecurityIncidentStatus.Open, SecurityIncidentStatus.Contained)
                or
                (SecurityIncidentStatus.Contained, SecurityIncidentStatus.Notifying);
        if (!allowed)
            return Result.Failure(SecurityIncidentErrors.InvalidTransition);
        if (target == SecurityIncidentStatus.Notifying && _offices.Count == 0)
            return Result.Failure(SecurityIncidentErrors.OfficesRequired);

        Status = target;
        UpdatedAtUtc = now;
        return Result.Success();
    }

    /// <summary>
    /// Marca la fecha en cada oficina pendiente y deja un evento por oficina, en la misma transacción. Las oficinas
    /// con motivo de «sin aviso» no reciben nada.
    /// </summary>
    public Result<IReadOnlyList<SecurityIncidentOffice>> RequestOfficeNotices(DateTime now)
    {
        if (Status == SecurityIncidentStatus.Closed)
            return Result.Failure<IReadOnlyList<SecurityIncidentOffice>>(SecurityIncidentErrors.Closed);
        if (Status != SecurityIncidentStatus.Notifying)
            return Result.Failure<IReadOnlyList<SecurityIncidentOffice>>(SecurityIncidentErrors.NotNotifying);
        var pending = _offices.Where(office => office.IsPendingNotice).ToList();
        if (pending.Count == 0)
            return Result.Failure<IReadOnlyList<SecurityIncidentOffice>>(SecurityIncidentErrors.NoOfficesPending);

        foreach (var office in pending)
        {
            office.MarkNoticeRequested(now);
            AddDomainEvent(
                new SecurityIncidentOfficeNoticeRequested(
                    Id,
                    office.OfficeTenantId,
                    DiscoveredAtUtc,
                    Severity,
                    office.AffectedByState.Total,
                    DataEncryption,
                    now
                )
            );
        }
        UpdatedAtUtc = now;
        return Result.Success<IReadOnlyList<SecurityIncidentOffice>>(pending);
    }

    /// <summary>Registra un aviso hecho fuera del sistema. El de oficina nombra una oficina del alcance.</summary>
    public Result<SecurityIncidentNotice> RecordNotice(
        SecurityIncidentNoticeKind kind,
        DateTime sentAtUtc,
        string? reference,
        Guid? officeTenantId,
        Guid recordedByUserId,
        DateTime now
    )
    {
        if (Status == SecurityIncidentStatus.Closed)
            return Result.Failure<SecurityIncidentNotice>(SecurityIncidentErrors.Closed);
        if (!Enum.IsDefined(kind))
            return Result.Failure<SecurityIncidentNotice>(SecurityIncidentErrors.InvalidNoticeKind);
        var sent = AsUtc(sentAtUtc);
        if (sent > now)
            return Result.Failure<SecurityIncidentNotice>(SecurityIncidentErrors.InvalidNoticeDate);
        var trimmed = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (trimmed?.Length > SecurityIncidentNotice.MaxReferenceLength)
            return Result.Failure<SecurityIncidentNotice>(SecurityIncidentErrors.InvalidReference);
        var namesOffice = officeTenantId is { } id && id != Guid.Empty;
        var officeOk =
            kind == SecurityIncidentNoticeKind.Office
                ? namesOffice && _offices.Exists(office => office.OfficeTenantId == officeTenantId)
                : !namesOffice;
        if (!officeOk)
            return Result.Failure<SecurityIncidentNotice>(SecurityIncidentErrors.OfficeNotInScope);
        if (recordedByUserId == Guid.Empty)
            return Result.Failure<SecurityIncidentNotice>(SecurityIncidentErrors.ActorRequired);

        var notice = SecurityIncidentNotice.Create(
            Id,
            kind,
            sent,
            trimmed,
            namesOffice ? officeTenantId : null,
            recordedByUserId,
            now
        );
        _notices.Add(notice);
        UpdatedAtUtc = now;
        return Result.Success(notice);
    }

    /// <summary>Cierra desde Notifying con resumen; cada oficina con aviso pedido o motivo de «sin aviso».</summary>
    public Result Close(string? summary, Guid closedByUserId, DateTime now)
    {
        if (Status == SecurityIncidentStatus.Closed)
            return Result.Failure(SecurityIncidentErrors.Closed);
        if (Status != SecurityIncidentStatus.Notifying)
            return Result.Failure(SecurityIncidentErrors.InvalidTransition);
        var trimmed = summary?.Trim() ?? string.Empty;
        if (trimmed.Length is < MinSummaryLength or > MaxSummaryLength)
            return Result.Failure(SecurityIncidentErrors.InvalidSummary);
        if (_offices.Exists(office => office.IsPendingNotice))
            return Result.Failure(SecurityIncidentErrors.OfficesPending);
        if (closedByUserId == Guid.Empty)
            return Result.Failure(SecurityIncidentErrors.ActorRequired);

        Status = SecurityIncidentStatus.Closed;
        ClosingSummary = trimmed;
        ClosedAtUtc = now;
        ClosedByUserId = closedByUserId;
        UpdatedAtUtc = now;
        return Result.Success();
    }

    // Una fecha sin zona se toma como UTC.
    private static DateTime AsUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
