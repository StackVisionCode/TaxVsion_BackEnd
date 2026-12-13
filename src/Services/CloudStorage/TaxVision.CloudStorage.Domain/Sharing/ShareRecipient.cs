using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.CloudStorage.Domain.Sharing;

public enum ShareRecipientKind
{
    User,
    Customer,
    Email,
}

/// <summary>
/// Autorizacion adicional bajo un ShareLink con visibilidad SpecificUsers,
/// TenantCustomers (restringido) o ExternalRecipients. Solo se instancia via los
/// factory internos de <see cref="ShareLink"/> (AddUserRecipient/AddCustomerRecipient/
/// AddExternalRecipient) — cada uno llena exactamente un campo segun Kind.
/// </summary>
public sealed class ShareRecipient : BaseEntity
{
    private ShareRecipient() { }

    public Guid ShareLinkId { get; private set; }
    public ShareRecipientKind Kind { get; private set; }

    [UserReference(
        UserReferenceKind.Credential,
        HandledBy = "CloudStorageUserOffboardedConsumer",
        Note = "Sale de los links activos donde era destinatario."
    )]
    public Guid? RecipientUserId { get; private set; }
    public Guid? RecipientCustomerId { get; private set; }
    public string? RecipientEmail { get; private set; }

    // SP-06: código de un solo uso y pase temporal del destinatario externo (solo hashes).
    public string? AccessCodeHash { get; private set; }
    public DateTime? AccessCodeIssuedAtUtc { get; private set; }
    public DateTime? AccessCodeExpiresAtUtc { get; private set; }
    public int AccessCodeAttempts { get; private set; }
    public DateTime? AccessBlockedUntilUtc { get; private set; }
    public string? AccessGrantHash { get; private set; }
    public DateTime? AccessGrantExpiresAtUtc { get; private set; }

    internal bool IsBlockedAt(DateTime nowUtc) => AccessBlockedUntilUtc is { } until && nowUtc < until;

    internal bool CanReceiveCodeAt(DateTime nowUtc) =>
        !IsBlockedAt(nowUtc)
        && (AccessCodeIssuedAtUtc is not { } issued || nowUtc >= issued.Add(ShareRecipientSecret.ResendCooldown));

    internal void IssueCode(string codeHash, DateTime nowUtc, DateTime linkExpiresAtUtc)
    {
        var expiry = nowUtc.Add(ShareRecipientSecret.CodeLifetime);
        AccessCodeHash = codeHash;
        AccessCodeIssuedAtUtc = nowUtc;
        AccessCodeExpiresAtUtc = expiry < linkExpiresAtUtc ? expiry : linkExpiresAtUtc;
        AccessCodeAttempts = 0;
        AccessBlockedUntilUtc = null;
    }

    internal Result VerifyCode(string candidateHash, string grantHash, DateTime nowUtc, DateTime linkExpiresAtUtc)
    {
        if (IsBlockedAt(nowUtc))
            return Result.Failure(ShareErrors.RecipientCodeLocked);
        if (AccessCodeHash is null || AccessCodeExpiresAtUtc is not { } expiry || nowUtc >= expiry)
            return Result.Failure(ShareErrors.RecipientCodeInvalid);
        if (!ShareRecipientSecret.SameHash(AccessCodeHash, candidateHash))
        {
            AccessCodeAttempts++;
            if (AccessCodeAttempts < ShareRecipientSecret.MaxAttempts)
                return Result.Failure(ShareErrors.RecipientCodeInvalid);
            // Agotó los intentos: el código muere y se bloquea un rato.
            AccessCodeHash = null;
            AccessBlockedUntilUtc = nowUtc.Add(ShareRecipientSecret.BlockDuration);
            return Result.Failure(ShareErrors.RecipientCodeLocked);
        }
        var grantExpiry = nowUtc.Add(ShareRecipientSecret.GrantLifetime);
        AccessCodeHash = null;
        AccessCodeAttempts = 0;
        AccessGrantHash = grantHash;
        AccessGrantExpiresAtUtc = grantExpiry < linkExpiresAtUtc ? grantExpiry : linkExpiresAtUtc;
        return Result.Success();
    }

    internal bool GrantsAccess(string grantHash, DateTime nowUtc) =>
        AccessGrantExpiresAtUtc is { } until
        && nowUtc < until
        && ShareRecipientSecret.SameHash(AccessGrantHash, grantHash);

    internal static ShareRecipient ForUser(Guid shareLinkId, Guid userId) =>
        new()
        {
            ShareLinkId = shareLinkId,
            Kind = ShareRecipientKind.User,
            RecipientUserId = userId,
        };

    internal static ShareRecipient ForCustomer(Guid shareLinkId, Guid customerId) =>
        new()
        {
            ShareLinkId = shareLinkId,
            Kind = ShareRecipientKind.Customer,
            RecipientCustomerId = customerId,
        };

    internal static ShareRecipient ForEmail(Guid shareLinkId, string email) =>
        new()
        {
            ShareLinkId = shareLinkId,
            Kind = ShareRecipientKind.Email,
            RecipientEmail = email.Trim().ToLowerInvariant(),
        };
}
