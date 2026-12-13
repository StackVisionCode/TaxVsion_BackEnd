using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Application.Contacts.Abstractions;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Application.Portal;

/// <summary>Correo y teléfono de la ficha del cliente del portal (los lee Customer con su propia sesión).</summary>
public sealed record PortalCustomerContact(string? Email, string? PhoneE164);

/// <summary>Puerto hacia <c>GET /customers/me/contact</c> de Customer, con el bearer del cliente.</summary>
public interface IPortalCustomerContactClient
{
    /// <summary>Null si Customer no respondió o no devolvió la ficha.</summary>
    Task<PortalCustomerContact?> GetAsync(string? callerBearerToken, CancellationToken ct);
}

public sealed record PortalChannelSubscription(bool Available, bool Subscribed);

public sealed record PortalMarketingSubscriptionsResponse(
    PortalChannelSubscription Email,
    PortalChannelSubscription Sms
);

/// <summary>PB-13 (D-75): si el cliente recibe hoy correos y SMS de las campañas de su oficina.</summary>
public sealed record GetPortalMarketingSubscriptionsQuery(Guid TenantId, PortalCustomerContact Contact);

/// <summary>
/// PB-13 (D-75): el cliente se da de baja o vuelve a suscribirse a un canal de las campañas de su oficina. La baja no
/// pide nada; volver a suscribirse guarda la prueba (WebForm, el texto mostrado, la fecha y el cliente).
/// </summary>
public sealed record SetPortalMarketingSubscriptionCommand(
    Guid TenantId,
    Guid CustomerId,
    Guid UserId,
    PortalCustomerContact Contact,
    CampaignChannel Channel,
    bool Subscribed,
    string? DisclosureText
);

public static class PortalMarketingSubscriptions
{
    /// <summary>Evidencia de la prueba: el portal y el cliente que la dio.</summary>
    public static string Evidence(Guid customerId) => $"Customer portal; customer {customerId:N}";

    /// <summary>
    /// Correo: sin baja de campañas ni baja en su contacto. SMS: con prueba de consentimiento y sin baja en su
    /// contacto (el STOP vive en el servicio Sms). Sin destino, el canal no está disponible.
    /// </summary>
    public static async Task<PortalMarketingSubscriptionsResponse> ReadAsync(
        Guid tenantId,
        PortalCustomerContact contact,
        IContactRepository contacts,
        IEmailUnsubscribeRepository unsubscribes,
        IMarketingConsentRepository consents,
        CancellationToken ct
    )
    {
        var email = EmailAddress.Normalize(contact.Email);
        var phone = PhoneE164.Normalize(contact.PhoneE164);

        var emailOn = false;
        if (email is not null)
        {
            var row = (await unsubscribes.ListByEmailsAsync(tenantId, [email], ct)).FirstOrDefault();
            var holder = await contacts.FindByDestinationAsync(tenantId, email, null, ct);
            emailOn = row?.IsUnsubscribed != true && holder?.IsOptedOut(CampaignChannel.Email) != true;
        }

        var smsOn = false;
        if (phone is not null)
        {
            var proven = await consents.ListProvenDestinationsAsync(tenantId, CampaignChannel.Sms, [phone], ct);
            var optedOut = await consents.ListSmsOptedOutDestinationsAsync(tenantId, [phone], ct);
            smsOn = proven.Contains(phone) && !optedOut.Contains(phone);
        }

        return new(new(email is not null, emailOn), new(phone is not null, smsOn));
    }
}

public static class GetPortalMarketingSubscriptionsHandler
{
    public static Task<PortalMarketingSubscriptionsResponse> Handle(
        GetPortalMarketingSubscriptionsQuery query,
        IContactRepository contacts,
        IEmailUnsubscribeRepository unsubscribes,
        IMarketingConsentRepository consents,
        CancellationToken ct
    ) => PortalMarketingSubscriptions.ReadAsync(query.TenantId, query.Contact, contacts, unsubscribes, consents, ct);
}

public static class SetPortalMarketingSubscriptionHandler
{
    public static async Task<Result<PortalMarketingSubscriptionsResponse>> Handle(
        SetPortalMarketingSubscriptionCommand command,
        IContactRepository contacts,
        IEmailUnsubscribeRepository unsubscribes,
        IMarketingConsentRepository consents,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (!MarketingConsent.IsConsentChannel(command.Channel))
            return Result.Failure<PortalMarketingSubscriptionsResponse>(MarketingConsentErrors.ChannelInvalid);
        var isEmail = command.Channel == CampaignChannel.Email;
        var destination = isEmail
            ? EmailAddress.Normalize(command.Contact.Email)
            : PhoneE164.Normalize(command.Contact.PhoneE164);
        if (destination is null)
            return Result.Failure<PortalMarketingSubscriptionsResponse>(MarketingConsentErrors.DestinationRequired);

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var holder = isEmail
            ? await contacts.FindByDestinationAsync(command.TenantId, destination, null, ct)
            : await contacts.FindByDestinationAsync(command.TenantId, null, destination, ct);
        var emailRow = isEmail
            ? (await unsubscribes.ListByEmailsAsync(command.TenantId, [destination], ct)).FirstOrDefault()
            : null;

        var applied = command.Subscribed
            ? await SubscribeAsync(command, destination, holder, emailRow, consents, nowUtc, ct)
            : await UnsubscribeAsync(command, destination, holder, emailRow, contacts, unsubscribes, nowUtc, ct);
        if (applied.IsFailure)
            return Result.Failure<PortalMarketingSubscriptionsResponse>(applied.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(
            await PortalMarketingSubscriptions.ReadAsync(
                command.TenantId,
                command.Contact,
                contacts,
                unsubscribes,
                consents,
                ct
            )
        );
    }

    // La baja no pide prueba. Correo: la baja de campañas de ese correo. SMS: la baja en su contacto (se crea si
    // falta); no es un STOP, así que los avisos del servicio por SMS siguen saliendo.
    private static async Task<Result> UnsubscribeAsync(
        SetPortalMarketingSubscriptionCommand command,
        string destination,
        Contact? holder,
        EmailUnsubscribe? emailRow,
        IContactRepository contacts,
        IEmailUnsubscribeRepository unsubscribes,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        if (command.Channel == CampaignChannel.Email)
        {
            if (emailRow is null)
            {
                var issued = EmailUnsubscribe.Issue(command.TenantId, destination, command.CustomerId, nowUtc);
                if (issued.IsFailure)
                    return Result.Failure(issued.Error);
                emailRow = issued.Value;
                await unsubscribes.AddAsync(emailRow, ct);
            }
            emailRow.Unsubscribe(nowUtc, EmailUnsubscribeSource.Portal);
            holder?.OptOut(CampaignChannel.Email);
            return Result.Success();
        }

        if (holder is null)
        {
            var created = Contact.Create(
                command.TenantId,
                null,
                null,
                destination,
                ContactSource.FromCustomer,
                command.CustomerId
            );
            if (created.IsFailure)
                return Result.Failure(created.Error);
            holder = created.Value;
            await contacts.AddAsync(holder, ct);
        }
        holder.OptOut(CampaignChannel.Sms);
        return Result.Success();
    }

    // Volver a suscribirse guarda la prueba (WebForm, texto mostrado, fecha y el cliente); todo se valida antes de
    // tocar filas.
    private static async Task<Result> SubscribeAsync(
        SetPortalMarketingSubscriptionCommand command,
        string destination,
        Contact? holder,
        EmailUnsubscribe? emailRow,
        IMarketingConsentRepository consents,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var proof = new ConsentProof(
            ConsentSource.WebForm,
            command.DisclosureText,
            PortalMarketingSubscriptions.Evidence(command.CustomerId)
        );
        IReadOnlyList<MarketingConsent> proofs;
        if (holder is not null)
        {
            var subscribed = holder.Subscribe(command.Channel, proof, command.UserId, nowUtc);
            if (subscribed.IsFailure)
                return Result.Failure(subscribed.Error);
            proofs = subscribed.Value;
        }
        else
        {
            var recorded = MarketingConsent.Record(
                command.TenantId,
                command.Channel,
                destination,
                null,
                proof,
                command.UserId,
                nowUtc
            );
            if (recorded.IsFailure)
                return Result.Failure(recorded.Error);
            proofs = [recorded.Value];
        }

        await consents.AddRangeAsync(proofs, ct);
        emailRow?.Resubscribe();
        return Result.Success();
    }
}
