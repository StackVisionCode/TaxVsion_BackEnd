using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Application.Contacts.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Contacts;

namespace TaxVision.Campaigns.Application.Contacts.Commands;

// ─────────────────────────── Create ───────────────────────────

/// <summary>
/// Alta manual de un contacto (source Manual). TenantId viene del JWT en el controller. CA-04: nace sin suscripción;
/// si trae canales con prueba, se suscribe a ellos en la misma transacción.
/// </summary>
public sealed record CreateContactCommand(
    Guid TenantId,
    string? Name,
    string? Email,
    string? PhoneE164,
    Guid ActorUserId = default,
    CampaignChannel ConsentChannels = CampaignChannel.None,
    ConsentProof? Proof = null
);

public static class CreateContactHandler
{
    public static async Task<Result<ContactResponse>> Handle(
        CreateContactCommand command,
        IContactRepository contacts,
        IMarketingConsentRepository consents,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var result = Contact.Create(
            command.TenantId,
            command.Name,
            command.Email,
            command.PhoneE164,
            ContactSource.Manual
        );
        if (result.IsFailure)
            return Result.Failure<ContactResponse>(result.Error);

        // Todo se valida antes de agregar: Wolverine guarda el DbContext aunque el handler falle.
        if (command.ConsentChannels != CampaignChannel.None)
        {
            if (command.Proof is null)
                return Result.Failure<ContactResponse>(MarketingConsentErrors.DisclosureRequired);
            var proofs = result.Value.Subscribe(
                command.ConsentChannels,
                command.Proof,
                command.ActorUserId,
                clock.GetUtcNow().UtcDateTime
            );
            if (proofs.IsFailure)
                return Result.Failure<ContactResponse>(proofs.Error);
            await consents.AddRangeAsync(proofs.Value, ct);
        }

        await contacts.AddAsync(result.Value, ct);
        await unitOfWork.SaveChangesAsync(ct); // dupe de destino → ConflictException (índice único filtrado)
        return Result.Success(ContactResponse.From(result.Value));
    }
}

// ─────────────────────────── Update ───────────────────────────

public sealed record UpdateContactCommand(
    Guid TenantId,
    Guid ContactId,
    string? Name,
    string? Email,
    string? PhoneE164
);

public static class UpdateContactHandler
{
    public static async Task<Result<ContactResponse>> Handle(
        UpdateContactCommand command,
        IContactRepository contacts,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var contact = await contacts.GetByIdAsync(command.TenantId, command.ContactId, ct);
        if (contact is null)
            return Result.Failure<ContactResponse>(ContactErrors.NotFound);

        var updated = contact.Update(command.Name, command.Email, command.PhoneE164);
        if (updated.IsFailure)
            return Result.Failure<ContactResponse>(updated.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(ContactResponse.From(contact));
    }
}

// ─────────────────────────── Delete ───────────────────────────

public sealed record DeleteContactCommand(Guid TenantId, Guid ContactId);

public static class DeleteContactHandler
{
    public static async Task<Result> Handle(
        DeleteContactCommand command,
        IContactRepository contacts,
        IContactListRepository lists,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var contact = await contacts.GetByIdAsync(command.TenantId, command.ContactId, ct);
        if (contact is null)
            return Result.Failure(ContactErrors.NotFound);

        await lists.RemoveMembershipsForContactAsync(command.TenantId, command.ContactId, ct);
        contacts.Remove(contact);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

// ─────────────────────────── Opt-out / Opt-in ───────────────────────────

/// <summary>
/// Cambia el consentimiento por canal. <paramref name="OptedOut"/> true = baja; volver a suscribir pide prueba nueva
/// (<see cref="SubscribeContactCommand"/>, CA-06).
/// </summary>
public sealed record SetContactOptOutCommand(Guid TenantId, Guid ContactId, CampaignChannel Channels, bool OptedOut);

public static class SetContactOptOutHandler
{
    public static async Task<Result<ContactResponse>> Handle(
        SetContactOptOutCommand command,
        IContactRepository contacts,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var contact = await contacts.GetByIdAsync(command.TenantId, command.ContactId, ct);
        if (contact is null)
            return Result.Failure<ContactResponse>(ContactErrors.NotFound);

        if (!command.OptedOut)
            return Result.Failure<ContactResponse>(MarketingConsentErrors.ProofRequired);

        contact.OptOut(command.Channels);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(ContactResponse.From(contact));
    }
}

// ─────────────────────────── Consent (CA-04/CA-06) ───────────────────────────

/// <summary>Suscribe correo y/o SMS con prueba: fuente, texto mostrado y evidencia; queda quién y cuándo.</summary>
public sealed record SubscribeContactCommand(
    Guid TenantId,
    Guid ContactId,
    Guid ActorUserId,
    CampaignChannel Channels,
    ConsentProof Proof
);

public static class SubscribeContactHandler
{
    public static async Task<Result<ContactResponse>> Handle(
        SubscribeContactCommand command,
        IContactRepository contacts,
        IMarketingConsentRepository consents,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var contact = await contacts.GetByIdAsync(command.TenantId, command.ContactId, ct);
        if (contact is null)
            return Result.Failure<ContactResponse>(ContactErrors.NotFound);

        var proofs = contact.Subscribe(
            command.Channels,
            command.Proof,
            command.ActorUserId,
            clock.GetUtcNow().UtcDateTime
        );
        if (proofs.IsFailure)
            return Result.Failure<ContactResponse>(proofs.Error);

        await consents.AddRangeAsync(proofs.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(ContactResponse.From(contact));
    }
}

/// <summary>Las pruebas de consentimiento de un contacto (auditoría), la más nueva primero.</summary>
public sealed record ListContactConsentsQuery(Guid TenantId, Guid ContactId);

public static class ListContactConsentsHandler
{
    public static async Task<IReadOnlyList<ContactConsentResponse>> Handle(
        ListContactConsentsQuery query,
        IMarketingConsentRepository consents,
        CancellationToken ct
    ) =>
        [
            .. (await consents.ListForContactAsync(query.TenantId, query.ContactId, ct)).Select(
                ContactConsentResponse.From
            ),
        ];
}
