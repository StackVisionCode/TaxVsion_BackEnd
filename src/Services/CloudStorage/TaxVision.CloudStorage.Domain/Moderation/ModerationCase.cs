using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;

namespace TaxVision.CloudStorage.Domain.Moderation;

public enum ModerationCaseState
{
    Open,
    NcmecReportStarted,
    NcmecReported,

    /// <summary>Se cerró sin reporte: el archivo se aprobó, se rechazó o el bloqueo se deshizo.</summary>
    Closed,
}

/// <summary>
/// F1-10 (PC-04, PC-09): caso de moderación de un archivo marcado. Lo abre un operador con un ticket; solo dentro de
/// un caso se ve la vista previa. El reporte a NCMEC es manual (D-43): el caso guarda cuándo empezó y el número del
/// CyberTipline que carga el operador. Es de la plataforma: no lo ve ni lo cambia la oficina.
/// </summary>
public sealed class ModerationCase : BaseEntity
{
    public const int ReportNumberMaxLength = 20;

    private ModerationCase() { }

    public Guid TenantId { get; private set; }
    public Guid FileId { get; private set; }
    public string TicketId { get; private set; } = default!;
    public ModerationCaseState State { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid OpenedByUserId { get; private set; }
    public DateTime OpenedAtUtc { get; private set; }
    public DateTime? NcmecReportStartedAtUtc { get; private set; }
    public string? CyberTiplineReportNumber { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    public bool IsOpen => ClosedAtUtc is null;

    /// <summary>CP-18 (D-41): último movimiento del caso; el plazo se cuenta desde aquí.</summary>
    public DateTime LastActivityAtUtc => ClosedAtUtc ?? NcmecReportStartedAtUtc ?? OpenedAtUtc;

    /// <summary>CP-18 (D-41): el caso se guarda el plazo desde que se cierra. Abierto no vence (PC-09).</summary>
    public bool IsExpired(DateTime nowUtc, TimeSpan retention) => !IsOpen && nowUtc - LastActivityAtUtc > retention;

    public static Result<ModerationCase> Open(
        Guid tenantId,
        Guid fileId,
        string? ticketId,
        Guid openedByUserId,
        DateTime nowUtc
    )
    {
        var ticket = PlatformTicket.Normalize(ticketId);
        if (ticket is null)
            return Result.Failure<ModerationCase>(PlatformTicket.Required);
        return Result.Success(
            new ModerationCase
            {
                TenantId = tenantId,
                FileId = fileId,
                TicketId = ticket,
                State = ModerationCaseState.Open,
                OpenedByUserId = openedByUserId,
                OpenedAtUtc = nowUtc,
            }
        );
    }

    /// <summary>Idempotente: un segundo intento conserva la fecha del primero.</summary>
    public Result StartNcmecReport(DateTime nowUtc)
    {
        if (State == ModerationCaseState.NcmecReportStarted)
            return Result.Success();
        if (!IsOpen)
            return Result.Failure(ContentModerationErrors.NcmecReportNotStarted);
        State = ModerationCaseState.NcmecReportStarted;
        NcmecReportStartedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Cierra el caso sin reporte. Con el reporte a NCMEC empezado no se cierra así.</summary>
    public Result CloseWithoutReport(DateTime nowUtc)
    {
        if (State != ModerationCaseState.Open)
            return Result.Failure(ContentModerationErrors.NcmecReportAlreadyStarted);
        State = ModerationCaseState.Closed;
        ClosedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>El número que da el CyberTipline al enviar el reporte; cierra el caso.</summary>
    public Result RecordCyberTiplineReport(string? reportNumber, DateTime nowUtc)
    {
        if (State != ModerationCaseState.NcmecReportStarted)
            return Result.Failure(ContentModerationErrors.NcmecReportNotStarted);
        var number = reportNumber?.Trim() ?? string.Empty;
        if (number.Length is 0 or > ReportNumberMaxLength || !number.All(char.IsAsciiDigit))
            return Result.Failure(ContentModerationErrors.CyberTiplineReportNumberInvalid);
        CyberTiplineReportNumber = number;
        State = ModerationCaseState.NcmecReported;
        ClosedAtUtc = nowUtc;
        return Result.Success();
    }
}
