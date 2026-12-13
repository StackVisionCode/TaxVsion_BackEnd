using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Customer.Domain.Privacy;

public enum PrivacyRequestKind
{
    Access,
    Erasure,
    Correction,
}

/// <summary>PB-08 (D-94): de quién son los datos; un miembro del equipo también puede pedir el borrado.</summary>
public enum PrivacyRequestSubject
{
    Client,
    StaffMember,
}

public enum PrivacyRequestStatus
{
    Open,
    InProgress,
    Completed,
    Rejected,
}

/// <summary>
/// PB-07 (D-13): solicitud de privacidad de un cliente (acceso, borrado o corrección) que atiende la oficina. El
/// plazo legal sale de <see cref="PrivacySettings.RequestDeadlineDays"/> al recibirla y queda fijo en la fila.
/// </summary>
public sealed class PrivacyRequest : TenantEntity
{
    public const int MaxDetailsLength = 2000;
    public const int MaxResponseLength = 4000;
    public const int MaxStaffNameLength = 200;
    public const int MaxStaffEmailLength = 256;

    private PrivacyRequest() { }

    public PrivacyRequestKind Kind { get; private set; }
    public PrivacyRequestSubject Subject { get; private set; }

    /// <summary>Cliente de la solicitud; nulo si la pide un miembro del equipo.</summary>
    public Guid? CustomerId { get; private set; }

    /// <summary>PB-08: miembro del equipo que pidió borrar su cuenta, con su nombre y correo al pedirlo.</summary>
    [UserReference(UserReferenceKind.Provenance)]
    public Guid? StaffUserId { get; private set; }
    public string? StaffDisplayName { get; private set; }
    public string? StaffEmail { get; private set; }
    public string? Details { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public DateOnly DueOn { get; private set; }
    public PrivacyRequestStatus Status { get; private set; }
    public string? Response { get; private set; }
    public DateTime? RespondedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? RespondedByUserId { get; private set; }

    /// <summary>Corrida de "Delete client" lanzada desde esta solicitud.</summary>
    public Guid? ErasureId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedByUserId { get; private set; }

    public DateTime? UpdatedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public bool IsClosed => Status is PrivacyRequestStatus.Completed or PrivacyRequestStatus.Rejected;

    public bool IsOverdue(DateOnly today) => !IsClosed && today > DueOn;

    public static Result<PrivacyRequest> Receive(
        Guid tenantId,
        PrivacyRequestKind kind,
        Guid customerId,
        string? details,
        DateOnly receivedOn,
        int deadlineDays,
        Guid byUserId,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || customerId == Guid.Empty)
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.CustomerRequired);
        if (byUserId == Guid.Empty)
            return Result.Failure<PrivacyRequest>(
                new Error("PrivacyRequest.CreatedBy", "CreatedByUserId is required.")
            );
        if (!Enum.IsDefined(kind))
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.InvalidKind);
        if (receivedOn > DateOnly.FromDateTime(nowUtc).AddDays(1))
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.ReceivedInFuture);
        if (deadlineDays is < PrivacySettings.MinDeadlineDays or > PrivacySettings.MaxDeadlineDays)
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.InvalidDeadline);

        var trimmed = string.IsNullOrWhiteSpace(details) ? null : details.Trim();
        if (trimmed is { Length: > MaxDetailsLength })
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.DetailsTooLong);

        var request = new PrivacyRequest
        {
            Kind = kind,
            CustomerId = customerId,
            Details = trimmed,
            ReceivedOn = receivedOn,
            DueOn = receivedOn.AddDays(deadlineDays),
            Status = PrivacyRequestStatus.Open,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = byUserId,
        };
        request.SetTenant(tenantId);
        return Result.Success(request);
    }

    /// <summary>PB-08 (D-94): un miembro del equipo pide borrar su cuenta. Decide la oficina (registros laborales).</summary>
    public static Result<PrivacyRequest> ReceiveFromStaff(
        Guid tenantId,
        Guid staffUserId,
        string displayName,
        string? email,
        string? details,
        DateOnly receivedOn,
        int deadlineDays,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || staffUserId == Guid.Empty || string.IsNullOrWhiteSpace(displayName))
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.StaffMemberRequired);
        if (deadlineDays is < PrivacySettings.MinDeadlineDays or > PrivacySettings.MaxDeadlineDays)
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.InvalidDeadline);

        var trimmed = string.IsNullOrWhiteSpace(details) ? null : details.Trim();
        if (trimmed is { Length: > MaxDetailsLength })
            return Result.Failure<PrivacyRequest>(PrivacyRequestErrors.DetailsTooLong);

        var name = displayName.Trim();
        var mail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        var request = new PrivacyRequest
        {
            Kind = PrivacyRequestKind.Erasure,
            Subject = PrivacyRequestSubject.StaffMember,
            StaffUserId = staffUserId,
            StaffDisplayName = name.Length > MaxStaffNameLength ? name[..MaxStaffNameLength] : name,
            StaffEmail = mail is { Length: > MaxStaffEmailLength } ? mail[..MaxStaffEmailLength] : mail,
            Details = trimmed,
            ReceivedOn = receivedOn,
            DueOn = receivedOn.AddDays(deadlineDays),
            Status = PrivacyRequestStatus.Open,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = staffUserId,
        };
        request.SetTenant(tenantId);
        return Result.Success(request);
    }

    /// <summary>Cambia el estado y guarda la respuesta. Cerrar (Completed/Rejected) exige respuesta.</summary>
    public Result ChangeStatus(PrivacyRequestStatus status, string? response, Guid byUserId, DateTime nowUtc)
    {
        if (!Enum.IsDefined(status))
            return Result.Failure(PrivacyRequestErrors.InvalidStatus);
        if (IsClosed)
            return Result.Failure(PrivacyRequestErrors.Closed);

        var trimmed = string.IsNullOrWhiteSpace(response) ? null : response.Trim();
        if (trimmed is { Length: > MaxResponseLength })
            return Result.Failure(PrivacyRequestErrors.ResponseTooLong);

        var closing = status is PrivacyRequestStatus.Completed or PrivacyRequestStatus.Rejected;
        if (closing && trimmed is null)
            return Result.Failure(PrivacyRequestErrors.ResponseRequired);

        Status = status;
        if (trimmed is not null)
        {
            Response = trimmed;
            RespondedAtUtc = nowUtc;
            RespondedByUserId = byUserId;
        }
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>"Delete client" lanzado desde una solicitud de borrado: queda en curso y enlazada.</summary>
    public Result LinkErasure(Guid erasureId, DateTime nowUtc)
    {
        if (Subject == PrivacyRequestSubject.StaffMember)
            return Result.Failure(PrivacyRequestErrors.StaffRequest);
        if (Kind != PrivacyRequestKind.Erasure)
            return Result.Failure(PrivacyRequestErrors.NotErasure);
        if (IsClosed)
            return Result.Failure(PrivacyRequestErrors.Closed);

        ErasureId = erasureId;
        Status = PrivacyRequestStatus.InProgress;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }
}

public static class PrivacyRequestErrors
{
    public static readonly Error NotFound = new("PrivacyRequest.NotFound", "Privacy request not found.");
    public static readonly Error CustomerRequired = new("PrivacyRequest.Customer", "Choose the client.");
    public static readonly Error InvalidKind = new("PrivacyRequest.Kind", "Choose access, deletion or correction.");
    public static readonly Error InvalidStatus = new("PrivacyRequest.Status", "Unknown status.");
    public static readonly Error ReceivedInFuture = new(
        "PrivacyRequest.ReceivedOn",
        "The received date can't be in the future."
    );
    public static readonly Error InvalidDeadline = new(
        "PrivacyRequest.Deadline",
        "The response deadline must be between 1 and 365 days."
    );
    public static readonly Error DetailsTooLong = new(
        "PrivacyRequest.DetailsTooLong",
        $"Details can't exceed {PrivacyRequest.MaxDetailsLength} characters."
    );
    public static readonly Error ResponseTooLong = new(
        "PrivacyRequest.ResponseTooLong",
        $"The response can't exceed {PrivacyRequest.MaxResponseLength} characters."
    );
    public static readonly Error ResponseRequired = new(
        "PrivacyRequest.ResponseRequired",
        "Write the response before closing the request."
    );
    public static readonly Error Closed = new("PrivacyRequest.Closed", "This request is already closed.");
    public static readonly Error NotErasure = new(
        "PrivacyRequest.NotErasure",
        "Only a deletion request can start Delete client."
    );
    public static readonly Error StaffMemberRequired = new(
        "PrivacyRequest.StaffMember",
        "The team member is required."
    );
    public static readonly Error StaffRequest = new(
        "PrivacyRequest.StaffRequest",
        "This request is from a team member; Delete client doesn't apply."
    );
    public static readonly Error CustomerMismatch = new(
        "PrivacyRequest.CustomerMismatch",
        "This privacy request belongs to another client."
    );
}
