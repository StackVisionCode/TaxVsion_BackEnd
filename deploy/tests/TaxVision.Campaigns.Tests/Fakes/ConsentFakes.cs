using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Offices;

namespace TaxVision.Campaigns.Tests.Fakes;

internal sealed class FakeMarketingConsentRepository : IMarketingConsentRepository
{
    public List<MarketingConsent> Rows { get; } = [];

    public Task AddRangeAsync(IEnumerable<MarketingConsent> consents, CancellationToken ct)
    {
        Rows.AddRange(consents);
        return Task.CompletedTask;
    }

    public Task<IReadOnlySet<string>> ListProvenDestinationsAsync(
        Guid tenantId,
        CampaignChannel channel,
        IReadOnlyCollection<string> destinations,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlySet<string>>(
            Rows.Where(r => r.TenantId == tenantId && r.Channel == channel && destinations.Contains(r.Destination))
                .Select(r => r.Destination)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
        );

    /// <summary>Contactos de la oficina, para saber quién se dio de baja del SMS.</summary>
    public FakeContactRepository? Contacts { get; init; }

    public Task<IReadOnlySet<string>> ListSmsOptedOutDestinationsAsync(
        Guid tenantId,
        IReadOnlyCollection<string> phones,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlySet<string>>(
            (Contacts?.Store ?? [])
                .Where(c =>
                    c.TenantId == tenantId
                    && c.PhoneE164 is not null
                    && phones.Contains(c.PhoneE164)
                    && c.IsOptedOut(CampaignChannel.Sms)
                )
                .Select(c => c.PhoneE164!)
                .ToHashSet(StringComparer.Ordinal)
        );

    public Task<IReadOnlyList<MarketingConsent>> ListForContactAsync(
        Guid tenantId,
        Guid contactId,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<MarketingConsent>>([
            .. Rows.Where(r => r.TenantId == tenantId && r.ContactId == contactId)
                .OrderByDescending(r => r.CapturedAtUtc),
        ]);

    /// <summary>Prueba de SMS de un teléfono, registrada por un empleado.</summary>
    public void ProveSms(Guid tenantId, string phoneE164) =>
        Rows.Add(
            MarketingConsent
                .Record(
                    tenantId,
                    CampaignChannel.Sms,
                    phoneE164,
                    null,
                    ConsentKit.Proof,
                    ConsentKit.Staff,
                    DateTime.UtcNow
                )
                .Value
        );
}

internal sealed class FakeMarketingConsentPolicyRepository : IMarketingConsentPolicyRepository
{
    public MarketingConsentPolicy? Stored { get; set; }

    public Task<MarketingConsentPolicy?> GetAsync(CancellationToken ct) => Task.FromResult(Stored);

    public Task<MarketingConsentRules> GetRulesAsync(CancellationToken ct) =>
        Task.FromResult(Stored?.Rules ?? MarketingConsentRules.Default);

    public Task<IReadOnlyList<MarketingConsentPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MarketingConsentPolicyChange>>([
            .. (Stored?.Changes ?? []).OrderByDescending(c => c.AtUtc).Take(take),
        ]);

    public Task AddAsync(MarketingConsentPolicy policy, CancellationToken ct)
    {
        Stored = policy;
        return Task.CompletedTask;
    }
}

internal sealed class FakeOfficeFooterRefRepository : IOfficeFooterRefRepository
{
    private readonly List<OfficeFooterRef> _rows = [];

    public Task<OfficeFooterRef?> GetAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult(_rows.Find(r => r.TenantId == tenantId));

    public Task AddAsync(OfficeFooterRef row, CancellationToken ct)
    {
        _rows.Add(row);
        return Task.CompletedTask;
    }

    /// <summary>Oficina con nombre, dirección (o sin ella) y correo.</summary>
    public FakeOfficeFooterRefRepository With(Guid tenantId, string? postalAddress, string? email = "office@smith.tax")
    {
        var office = OfficeFooterRef.Create(tenantId);
        office.Apply(1, "Smith Tax", postalAddress, DateTime.UtcNow, email);
        _rows.Add(office);
        return this;
    }
}

/// <summary>Prueba de consentimiento de las pruebas.</summary>
internal static class ConsentKit
{
    public static readonly Guid Staff = new("5aff0000-0000-0000-0000-00000000c0de");

    public static readonly ConsentProof Proof = new(
        ConsentSource.Manual,
        "I agree to receive marketing messages from Smith Tax. Reply STOP to opt out.",
        "Signed form at the front desk"
    );

    /// <summary>Contacto suscrito a los canales con prueba.</summary>
    public static Contact Subscribed(Contact contact, CampaignChannel channels)
    {
        contact.Subscribe(channels, Proof, Staff, DateTime.UtcNow);
        return contact;
    }
}
