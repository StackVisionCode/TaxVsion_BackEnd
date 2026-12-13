using TaxVision.Customer.Domain.Erasure;

namespace TaxVision.Customer.Application.Customers.Erasure;

/// <summary>PB-07: ¿se puede borrar el cliente hoy? Si no, por qué y desde cuándo.</summary>
public sealed record GetCustomerErasureEligibilityQuery(Guid TenantId, Guid CustomerId);

/// <summary>PB-07: "Delete client". <paramref name="PrivacyRequestId"/> enlaza una solicitud de borrado.</summary>
public sealed record EraseCustomerCommand(
    Guid TenantId,
    Guid CustomerId,
    Guid RequestedByUserId,
    Guid? PrivacyRequestId
);

/// <summary>PB-07: estado de la última corrida de borrado del cliente.</summary>
public sealed record GetCustomerErasureQuery(Guid TenantId, Guid CustomerId);

/// <summary>PB-07: vuelve a pedir el borrado a los servicios que no acusaron.</summary>
public sealed record RetryCustomerErasureCommand(Guid TenantId, Guid CustomerId);

public sealed record CustomerErasureBlockerResponse(string Code, string Reason, DateTime? AvailableOnUtc)
{
    public static CustomerErasureBlockerResponse From(CustomerErasureBlocker blocker) =>
        new(blocker.Code, blocker.Reason, blocker.AvailableOnUtc);
}

public sealed record CustomerErasureEligibilityResponse(
    bool CanErase,
    bool AlreadyErased,
    IReadOnlyList<CustomerErasureBlockerResponse> Blockers
);

public sealed record CustomerErasureStepResponse(
    string Service,
    DateTime CompletedAtUtc,
    long AnonymizedRecords,
    long DeletedRecords,
    int DeletedFiles,
    string? Retained
);

public sealed record CustomerErasureResponse(
    Guid ErasureId,
    Guid CustomerId,
    DateTime RequestedAtUtc,
    DateTime? CompletedAtUtc,
    int Attempt,
    Guid? PrivacyRequestId,
    IReadOnlyList<CustomerErasureStepResponse> Steps,
    IReadOnlyList<string> PendingServices
)
{
    public static CustomerErasureResponse From(CustomerErasure erasure) =>
        new(
            erasure.Id,
            erasure.CustomerId,
            erasure.RequestedAtUtc,
            erasure.CompletedAtUtc,
            erasure.Attempt,
            erasure.PrivacyRequestId,
            erasure
                .Steps.OrderBy(s => s.CompletedAtUtc)
                .Select(s => new CustomerErasureStepResponse(
                    s.Service,
                    s.CompletedAtUtc,
                    s.AnonymizedRecords,
                    s.DeletedRecords,
                    s.DeletedFiles,
                    s.Retained
                ))
                .ToList(),
            erasure.PendingServices
        );
}
