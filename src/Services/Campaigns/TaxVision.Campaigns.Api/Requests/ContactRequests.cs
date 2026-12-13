using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Api.Requests;

// ─────────────────────────── Contacts ───────────────────────────

/// <summary>Alta de contacto. CA-04: sin <c>Consent</c> nace sin suscripción a marketing.</summary>
public sealed record CreateContactRequest(
    string? Name,
    string? Email,
    string? PhoneE164,
    ContactConsentRequest? Consent = null
);

/// <summary>
/// CA-04/CA-06: prueba de consentimiento por canal (correo y/o SMS): cómo se obtuvo, el texto que vio la persona y una
/// evidencia opcional (URL del formulario, nota). Quién y cuándo salen de la sesión.
/// </summary>
public sealed record ContactConsentRequest(
    IReadOnlyList<CampaignChannel>? Channels,
    ConsentSource Source,
    string? DisclosureText,
    string? Evidence = null
)
{
    public CampaignChannel ToFlag() =>
        Channels is null ? CampaignChannel.None : Channels.Aggregate(CampaignChannel.None, (acc, c) => acc | c);

    public ConsentProof ToProof() => new(Source, DisclosureText, Evidence);
}

public sealed record UpdateContactRequest(string? Name, string? Email, string? PhoneE164);

/// <summary>Baja por canal (<c>OptedOut=true</c>). Volver a suscribir pide prueba: <c>POST contacts/{id}/consent</c>.</summary>
public sealed record SetContactOptOutRequest(IReadOnlyList<CampaignChannel> Channels, bool OptedOut)
{
    public CampaignChannel ToFlag() =>
        Channels is null ? CampaignChannel.None : Channels.Aggregate(CampaignChannel.None, (acc, c) => acc | c);
}

// ─────────────────────────── Contact lists ───────────────────────────

public sealed record CreateContactListRequest(string Name, string? Description);

public sealed record UpdateContactListRequest(string Name, string? Description);

public sealed record AddListMemberRequest(Guid ContactId);

/// <summary>Agrega clientes seleccionados (ids del directorio de Customer) como miembros de la lista.</summary>
public sealed record AddCustomersToListRequest(IReadOnlyList<Guid>? CustomerIds);

/// <summary>Import CSV: contenido crudo <c>name,email,phone</c> por línea (encabezado opcional).</summary>
public sealed record ImportContactsRequest(string Csv, ContactConsentRequest? Consent = null);

// ─────────────────────────── Audience send ───────────────────────────

public sealed record ManualAudienceEntryRequest(string? Email, string? PhoneE164);

/// <summary>Envío inmediato resolviendo audiencia desde listas, clientes (Customer) y/o entradas manuales.</summary>
public sealed record SendToAudienceRequest(
    IReadOnlyList<Guid>? ContactListIds,
    IReadOnlyList<ManualAudienceEntryRequest>? Manual,
    bool IncludeCustomers = false,
    // Clientes seleccionados (fuente "Clients" acotada). No vacío ⇒ solo esos; vacío + IncludeCustomers ⇒ todos.
    IReadOnlyList<Guid>? CustomerIds = null
);
