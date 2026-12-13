using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Domain.Contacts;

/// <summary>
/// Aggregate root de un <b>contacto</b> — la libreta propia de Campaigns (puede NO ser cliente),
/// importable y con opt-out/consentimiento por canal (<c>Domain_Design.md §6</c>). Larga vida y
/// editable fuera de una campaña; la campaña solo lo referencia por id. SIN dinero.
/// El destino se guarda normalizado (email en minúsculas, teléfono trim) para dedupe estable.
/// </summary>
public sealed class Contact : TenantEntity
{
    public const int MaxNameLength = 200;
    public const int MaxEmailLength = 320;
    public const int MaxPhoneLength = 32;

    private Contact() { }

    public string? Name { get; private set; }

    /// <summary>Email normalizado (trim + minúsculas). Null si el contacto no tiene email.</summary>
    public string? Email { get; private set; }

    /// <summary>Teléfono E.164 (trim). Null si el contacto no tiene teléfono.</summary>
    public string? PhoneE164 { get; private set; }

    public ContactSource Source { get; private set; }

    /// <summary>Id del cliente en Customer si además es cliente (source <see cref="ContactSource.FromCustomer"/>); si no, null.</summary>
    public Guid? CustomerRef { get; private set; }

    /// <summary>Canales de los que el contacto se dio de baja (consentimiento). Un canal opt-out se excluye/omite al materializar la audiencia.</summary>
    public CampaignChannel OptedOutChannels { get; private set; }

    /// <summary>
    /// CA-04 (D-74): canales de marketing a los que el contacto está suscrito. Nace sin ninguno; correo y SMS se
    /// suscriben solo con prueba (<see cref="Subscribe"/>). Un contacto que viene de un cliente trae el correo, que
    /// sigue mandando la política de contacto del cliente.
    /// </summary>
    public CampaignChannel SubscribedChannels { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static Result<Contact> Create(
        Guid tenantId,
        string? name,
        string? email,
        string? phoneE164,
        ContactSource source,
        Guid? customerRef = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<Contact>(ContactErrors.TenantRequired);

        var norm = Normalize(name, email, phoneE164);
        if (norm.IsFailure)
            return Result.Failure<Contact>(norm.Error);

        var now = DateTime.UtcNow;
        var contact = new Contact
        {
            Id = Guid.NewGuid(),
            Name = norm.Value.Name,
            Email = norm.Value.Email,
            PhoneE164 = norm.Value.Phone,
            Source = source,
            CustomerRef = customerRef,
            OptedOutChannels = CampaignChannel.None,
            SubscribedChannels = source == ContactSource.FromCustomer ? CampaignChannel.Email : CampaignChannel.None,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        contact.SetTenant(tenantId);
        return Result.Success(contact);
    }

    public Result Update(string? name, string? email, string? phoneE164)
    {
        var norm = Normalize(name, email, phoneE164);
        if (norm.IsFailure)
            return Result.Failure(norm.Error);

        // La prueba es del destino: si cambia, el canal queda sin suscripción hasta tener prueba nueva.
        if (Source != ContactSource.FromCustomer && norm.Value.Email != Email)
            SubscribedChannels &= ~CampaignChannel.Email;
        if (norm.Value.Phone != PhoneE164)
            SubscribedChannels &= ~CampaignChannel.Sms;
        Name = norm.Value.Name;
        Email = norm.Value.Email;
        PhoneE164 = norm.Value.Phone;
        Touch();
        return Result.Success();
    }

    /// <summary>Marca el/los canal(es) como opt-out (idempotente). Volver a suscribir pide prueba nueva.</summary>
    public void OptOut(CampaignChannel channels)
    {
        OptedOutChannels |= channels;
        SubscribedChannels &= ~channels;
        Touch();
    }

    /// <summary>
    /// CA-04/CA-06: suscribe correo y/o SMS con una prueba nueva (también tras una baja). Devuelve una prueba por
    /// canal para guardar; sin destino del canal o sin texto mostrado, falla y no cambia nada.
    /// </summary>
    public Result<IReadOnlyList<MarketingConsent>> Subscribe(
        CampaignChannel channels,
        ConsentProof proof,
        Guid byUserId,
        DateTime nowUtc
    )
    {
        var requested = Enum.GetValues<CampaignChannel>()
            .Where(c => c != CampaignChannel.None && channels.HasFlag(c))
            .ToList();
        if (requested.Count == 0 || requested.Any(c => !MarketingConsent.IsConsentChannel(c)))
            return Result.Failure<IReadOnlyList<MarketingConsent>>(MarketingConsentErrors.ChannelInvalid);

        var proofs = new List<MarketingConsent>();
        foreach (var channel in requested)
        {
            var recorded = MarketingConsent.Record(
                TenantId,
                channel,
                DestinationFor(channel),
                Id,
                proof,
                byUserId,
                nowUtc
            );
            if (recorded.IsFailure)
                return Result.Failure<IReadOnlyList<MarketingConsent>>(recorded.Error);
            proofs.Add(recorded.Value);
        }

        OptedOutChannels &= ~channels;
        SubscribedChannels |= channels;
        Touch();
        return Result.Success<IReadOnlyList<MarketingConsent>>(proofs);
    }

    public bool IsOptedOut(CampaignChannel channel) => OptedOutChannels.HasFlag(channel);

    /// <summary>Correo y SMS piden suscripción; los demás canales no pasan por aquí.</summary>
    public bool IsSubscribed(CampaignChannel channel) =>
        !MarketingConsent.IsConsentChannel(channel) || SubscribedChannels.HasFlag(channel);

    /// <summary>
    /// Destino resuelto para un canal, o null si el contacto no tiene destino para ese canal. Push e In-App van al
    /// cliente (su cuenta de portal la resuelve Notification): sin cliente detrás no hay destino.
    /// </summary>
    public string? DestinationFor(CampaignChannel channel) =>
        channel switch
        {
            CampaignChannel.Email => Email,
            CampaignChannel.Sms or CampaignChannel.WhatsApp => PhoneE164,
            CampaignChannel.Push or CampaignChannel.InApp => CustomerRef?.ToString("N"),
            _ => null,
        };

    private static Result<(string? Name, string? Email, string? Phone)> Normalize(
        string? name,
        string? email,
        string? phone
    )
    {
        var n = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        string? e = null;
        if (!string.IsNullOrWhiteSpace(email))
        {
            if (email.Trim().Length > MaxEmailLength)
                return Result.Failure<(string?, string?, string?)>(ContactErrors.EmailTooLong);
            e = EmailAddress.Normalize(email);
            if (e is null)
                return Result.Failure<(string?, string?, string?)>(ContactErrors.EmailInvalid);
        }

        // El teléfono, si viene, debe ser E.164 (con código de país) — se normaliza o se rechaza.
        string? p = null;
        if (!string.IsNullOrWhiteSpace(phone))
        {
            p = Domain.PhoneE164.Normalize(phone);
            if (p is null)
                return Result.Failure<(string?, string?, string?)>(ContactErrors.PhoneNotE164);
        }

        if (e is null && p is null)
            return Result.Failure<(string?, string?, string?)>(ContactErrors.DestinationRequired);
        if (n is { Length: > MaxNameLength })
            return Result.Failure<(string?, string?, string?)>(ContactErrors.NameTooLong);

        return Result.Success((n, e, p));
    }

    private void Touch() => UpdatedAtUtc = DateTime.UtcNow;
}
