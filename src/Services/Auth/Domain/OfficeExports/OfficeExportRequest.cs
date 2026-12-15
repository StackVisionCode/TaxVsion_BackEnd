using System.Globalization;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.OfficeExports;

/// <summary>Estado de la oficina cuando pidió sus datos.</summary>
public enum OfficeExportOfficeState
{
    Blocked = 1,
    Closed = 2,
}

/// <summary>Para qué pide los datos el administrador.</summary>
public enum OfficeExportPurpose
{
    KeepRecords = 1,
    MoveToAnotherSystem = 2,
    ClosingTheOffice = 3,
    LegalOrTaxRequest = 4,
    Other = 5,
}

/// <summary>Únicos motivos para no liberar. Deber dinero no es uno de ellos.</summary>
public enum OfficeExportDeclineReason
{
    IdentityNotConfirmed = 1,
    SuspectedFraud = 2,
    LegalOrder = 3,
}

/// <summary>Pending → Released | Declined | Withdrawn (la oficina volvió a estar activa).</summary>
public enum OfficeExportRequestStatus
{
    Pending,
    Released,
    Declined,
    Withdrawn,
}

/// <summary>
/// Pedido de exportación de los datos de una oficina bloqueada o cerrada. Lo envía su administrador y lo responde un
/// operador de TaxOffix; las descargas se abren solo mientras dura la liberación. Es de la oficina de plataforma; la
/// oficina que pide va en <see cref="OfficeTenantId"/>. No se borra.
/// </summary>
public sealed class OfficeExportRequest : AggregateRoot
{
    public const int MaxNoteLength = 1000;
    private const int FirstTicket = 1000;

    private OfficeExportRequest() { }

    /// <summary>Consecutivo que asigna la base; se muestra como <see cref="TicketNumber"/>.</summary>
    public int Sequence { get; private set; }

    public Guid OfficeTenantId { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Administrador que pidió los datos; evidencia.")]
    public Guid RequestedByUserId { get; private set; }

    public OfficeExportOfficeState OfficeState { get; private set; }
    public OfficeExportPurpose Purpose { get; private set; }
    public string? Note { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public OfficeExportRequestStatus Status { get; private set; }

    /// <summary>Último aviso a los operadores (el del pedido o un recordatorio).</summary>
    public DateTime LastAlertAtUtc { get; private set; }

    public DateTime? ResolvedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que respondió; evidencia.")]
    public Guid? ResolvedByUserId { get; private set; }

    /// <summary>Hasta cuándo se puede descargar, si se liberó.</summary>
    public DateTime? ReleasedUntilUtc { get; private set; }

    public OfficeExportDeclineReason? DeclineReason { get; private set; }

    /// <summary>Nota interna del operador; la oficina no la ve.</summary>
    public string? OperatorNote { get; private set; }

    public bool IsPending => Status == OfficeExportRequestStatus.Pending;

    public string TicketNumber => string.Create(CultureInfo.InvariantCulture, $"EX-{FirstTicket + Sequence}");

    public bool IsReleaseInForce(DateTime nowUtc) =>
        Status == OfficeExportRequestStatus.Released && ReleasedUntilUtc is { } until && nowUtc < until;

    public static Result<OfficeExportRequest> Send(
        Guid officeTenantId,
        Guid requestedByUserId,
        OfficeExportOfficeState officeState,
        OfficeExportPurpose purpose,
        string? note,
        DateTime nowUtc
    )
    {
        if (!Enum.IsDefined(purpose))
            return Result.Failure<OfficeExportRequest>(OfficeExportErrors.PurposeRequired);
        var trimmed = Trim(note);
        if (trimmed?.Length > MaxNoteLength)
            return Result.Failure<OfficeExportRequest>(OfficeExportErrors.NoteTooLong);
        // «Otro» sin explicar no le dice nada a quien responde.
        if (purpose == OfficeExportPurpose.Other && trimmed is null)
            return Result.Failure<OfficeExportRequest>(OfficeExportErrors.NoteRequired);

        var request = new OfficeExportRequest
        {
            OfficeTenantId = officeTenantId,
            RequestedByUserId = requestedByUserId,
            OfficeState = officeState,
            Purpose = purpose,
            Note = trimmed,
            RequestedAtUtc = nowUtc,
            LastAlertAtUtc = nowUtc,
            Status = OfficeExportRequestStatus.Pending,
        };
        request.SetTenant(PlatformTenant.Id);
        return Result.Success(request);
    }

    /// <summary>Abre todas las descargas hasta <paramref name="until"/>.</summary>
    public Result Release(Guid operatorUserId, DateTime until, string? operatorNote, DateTime nowUtc)
    {
        if (!IsPending)
            return Result.Failure(OfficeExportErrors.NotPending);
        var note = Trim(operatorNote);
        if (note?.Length > MaxNoteLength)
            return Result.Failure(OfficeExportErrors.NoteTooLong);
        ReleasedUntilUtc = until;
        Resolve(OfficeExportRequestStatus.Released, operatorUserId, note, nowUtc);
        return Result.Success();
    }

    /// <summary>No se libera, solo por un motivo de la lista. La oficina ve el motivo y puede pedir otra vez.</summary>
    public Result Decline(Guid operatorUserId, OfficeExportDeclineReason reason, string? operatorNote, DateTime nowUtc)
    {
        if (!IsPending)
            return Result.Failure(OfficeExportErrors.NotPending);
        if (!Enum.IsDefined(reason))
            return Result.Failure(OfficeExportErrors.DeclineReasonRequired);
        var note = Trim(operatorNote);
        if (note is null)
            return Result.Failure(OfficeExportErrors.DeclineNoteRequired);
        if (note.Length > MaxNoteLength)
            return Result.Failure(OfficeExportErrors.NoteTooLong);
        DeclineReason = reason;
        Resolve(OfficeExportRequestStatus.Declined, operatorUserId, note, nowUtc);
        return Result.Success();
    }

    /// <summary>La oficina volvió a estar activa: ya no hace falta.</summary>
    public bool Withdraw(DateTime nowUtc)
    {
        if (!IsPending)
            return false;
        Resolve(OfficeExportRequestStatus.Withdrawn, null, null, nowUtc);
        return true;
    }

    /// <summary>¿Toca volver a avisar a los operadores? Nunca se libera sola.</summary>
    public bool RemindOperators(TimeSpan every, DateTime nowUtc)
    {
        if (!IsPending || nowUtc - LastAlertAtUtc < every)
            return false;
        LastAlertAtUtc = nowUtc;
        return true;
    }

    private void Resolve(OfficeExportRequestStatus status, Guid? byUserId, string? note, DateTime nowUtc)
    {
        Status = status;
        ResolvedAtUtc = nowUtc;
        ResolvedByUserId = byUserId;
        OperatorNote = note;
    }

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
