using BuildingBlocks.Results;

namespace TaxVision.Customer.Domain.Customers;

/// <summary>PB-07: errores de "Delete client". Los bloqueos se mapean a 409.</summary>
public static class CustomerErasureErrors
{
    public static readonly Error AlreadyErased = new(
        "Customer.Erasure.AlreadyErased",
        "This client was already deleted."
    );

    public static readonly Error ChecksUnavailable = new(
        "Customer.Erasure.ChecksUnavailable",
        "We couldn't check the legal holds and retention periods right now. Try again in a moment."
    );

    public static Error Blocked(string reason) => new("Customer.Erasure.Blocked", reason);
}
