using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Api.Requests;

/// <summary>PB-07: "Delete client", opcionalmente desde una solicitud de borrado.</summary>
public sealed record EraseCustomerRequest(Guid? PrivacyRequestId = null);

/// <summary>PB-07: alta de una solicitud de privacidad.</summary>
public sealed record ReceivePrivacyRequestRequest(
    PrivacyRequestKind Kind,
    Guid CustomerId,
    DateOnly ReceivedOn,
    string? Details = null
);

/// <summary>PB-07: cambio de estado y respuesta.</summary>
public sealed record ChangePrivacyRequestStatusRequest(PrivacyRequestStatus Status, string? Response = null);

/// <summary>PB-07: reglas de privacidad de la plataforma (consola).</summary>
public sealed record UpdatePrivacySettingsRequest(
    int RequestDeadlineDays,
    int ReturnRetentionYears,
    int? ArchivedClientReviewYears = null
);
