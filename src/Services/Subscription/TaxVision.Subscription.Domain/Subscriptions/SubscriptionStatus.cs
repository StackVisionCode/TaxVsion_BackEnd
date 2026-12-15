namespace TaxVision.Subscription.Domain.Subscriptions;

public enum SubscriptionStatus
{
    Draft,
    Trialing,
    Active,
    PastDue,
    Suspended,
    Cancelled,
    Expired,
}

public static class SubscriptionStatusRules
{
    /// <summary>Los estados que cortan el acceso de la oficina; los mismos que usa Auth al recibir el cambio.</summary>
    public static bool BlocksAccess(this SubscriptionStatus status) =>
        status is SubscriptionStatus.Suspended or SubscriptionStatus.Cancelled or SubscriptionStatus.Expired;
}
