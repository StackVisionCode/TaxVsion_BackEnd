using System.Globalization;
using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Domain.Plans;

/// <summary>
/// Matriz comercial aprobada (COM-008/010/011/015, CMP-013; anexo de planes §5). Enterprise solo suma: los tres
/// accesos, External Drive y las cuotas nuevas en ilimitado; lo demás se copia de su edición. Pro y Starter fijan todas
/// las claves de plataforma de forma explícita. Precio, asientos, almacenamiento e invitaciones nunca salen de aquí.
/// </summary>
public static class CommercialEditionMatrix
{
    private const long Mib = 1024L * 1024;

    public static IReadOnlyCollection<EntitlementSeed> Enterprise { get; } =
    [
        Flag(ApplicationAccessEntitlementCatalog.ClientPortal, true),
        Flag(ApplicationAccessEntitlementCatalog.ClientMobile, true),
        Flag(ApplicationAccessEntitlementCatalog.CrmMobile, true),
        Flag(StorageEntitlementCatalog.ExternalDrive, true),
        Unlimited(SignatureEntitlementCatalog.RequestsPerPeriod),
        Unlimited(CommunicationEntitlementCatalog.RecordingMinutesPerPeriod),
        Unlimited(CommunicationEntitlementCatalog.TranscriptMinutesPerPeriod),
        Unlimited(CommunicationEntitlementCatalog.MaxConcurrentMeetings),
        Unlimited(MailboxEntitlementCatalog.MaxConnectedMailboxes),
    ];

    public static IReadOnlyCollection<EntitlementSeed> Pro { get; } =
        Differentiated(
            new Tier(
                Signature: (Requests: 250, Documents: 10, Signers: 20, Channels: "Email,Sms"),
                Meetings: (Minutes: 60, Participants: 6, Concurrent: 2),
                Calls: (Concurrent: 2, MonthlyMinutes: 400, CallMinutes: 60),
                Recording: (Enabled: true, MinutesPerPeriod: 600, TranscriptPerPeriod: 300),
                AiDocuments: 100,
                Mailboxes: 5,
                Campaigns: 25_000,
                ClientPortal: true,
                PortalAccounts: ClientAccessEntitlementCatalog.ProPortalAccounts
            )
        );

    public static IReadOnlyCollection<EntitlementSeed> Starter { get; } =
        Differentiated(
            new Tier(
                Signature: (Requests: 50, Documents: 5, Signers: 10, Channels: "Email"),
                Meetings: (Minutes: 40, Participants: 4, Concurrent: 1),
                Calls: (Concurrent: 1, MonthlyMinutes: 200, CallMinutes: 30),
                Recording: (Enabled: false, MinutesPerPeriod: 0, TranscriptPerPeriod: 0),
                AiDocuments: 50,
                Mailboxes: 2,
                Campaigns: 5_000,
                // Decisión del dueño (2026-11-30): Starter sin portal web del cliente.
                ClientPortal: false,
                PortalAccounts: ClientAccessEntitlementCatalog.StarterPortalAccounts
            )
        );

    private sealed record Tier(
        (int Requests, int Documents, int Signers, string Channels) Signature,
        (int Minutes, int Participants, int Concurrent) Meetings,
        (int Concurrent, int MonthlyMinutes, int CallMinutes) Calls,
        (bool Enabled, int MinutesPerPeriod, int TranscriptPerPeriod) Recording,
        int AiDocuments,
        int Mailboxes,
        int Campaigns,
        bool ClientPortal,
        int PortalAccounts
    );

    // Lo que no se diferencia (tamaños de archivo y PDF, páginas, token, conservación, purga, portal) va con el valor
    // de plataforma, escrito igual de explícito.
    private static IReadOnlyCollection<EntitlementSeed> Differentiated(Tier tier) =>
        [
            Flag(ApplicationAccessEntitlementCatalog.ClientPortal, tier.ClientPortal),
            Flag(ApplicationAccessEntitlementCatalog.ClientMobile, false),
            Flag(ApplicationAccessEntitlementCatalog.CrmMobile, false),
            Flag(StorageEntitlementCatalog.ExternalDrive, false),
            Long(StorageEntitlementCatalog.MaxFileBytes, 25 * Mib),
            Platform(StorageEntitlementCatalog.FileTypeGroups),
            Int(SignatureEntitlementCatalog.RequestsPerPeriod, tier.Signature.Requests),
            Int(SignatureEntitlementCatalog.MaxDocumentsPerRequest, tier.Signature.Documents),
            Int(SignatureEntitlementCatalog.MaxSignersPerRequest, tier.Signature.Signers),
            Long(SignatureEntitlementCatalog.MaxPdfBytes, 25 * Mib),
            Int(SignatureEntitlementCatalog.MaxPagesPerDocument, 100),
            Int(SignatureEntitlementCatalog.MaxTokenHours, 720),
            Int(SignatureEntitlementCatalog.MinRetentionYears, 7),
            Flag(SignatureEntitlementCatalog.PurgeAllowed, false),
            new(SignatureEntitlementCatalog.Channels, EntitlementValueType.String, tier.Signature.Channels),
            Int(CommunicationEntitlementCatalog.MaxMeetingMinutes, tier.Meetings.Minutes),
            Int(CommunicationEntitlementCatalog.MaxParticipantsPerMeeting, tier.Meetings.Participants),
            Int(CommunicationEntitlementCatalog.MaxConcurrentMeetings, tier.Meetings.Concurrent),
            Flag(CommunicationEntitlementCatalog.CallsEnabled, true),
            Flag(CommunicationEntitlementCatalog.SupportChatEnabled, true),
            Int(CommunicationEntitlementCatalog.MaxConcurrentCalls, tier.Calls.Concurrent),
            Int(CommunicationEntitlementCatalog.MaxMonthlyMinutes, tier.Calls.MonthlyMinutes),
            Int(CommunicationEntitlementCatalog.MaxCallMinutes, tier.Calls.CallMinutes),
            Flag(CommunicationEntitlementCatalog.RecordingEnabled, tier.Recording.Enabled),
            Flag(CommunicationEntitlementCatalog.RecordingVideoEnabled, tier.Recording.Enabled),
            Flag(CommunicationEntitlementCatalog.TranscriptEnabled, tier.Recording.Enabled),
            // Sin grabación, los topes por grabación quedan en su valor (no aplican).
            Int(CommunicationEntitlementCatalog.MaxRecordingMinutesMeeting, 60),
            Int(CommunicationEntitlementCatalog.MaxRecordingMinutesAudioCall, 60),
            Int(CommunicationEntitlementCatalog.MaxRecordingMinutesVideoCall, 60),
            Int(CommunicationEntitlementCatalog.RecordingMinutesPerPeriod, tier.Recording.MinutesPerPeriod),
            Int(CommunicationEntitlementCatalog.TranscriptMinutesPerPeriod, tier.Recording.TranscriptPerPeriod),
            Int(FinancialInsightsEntitlementCatalog.DocumentsPerMonth, tier.AiDocuments),
            Int(MailboxEntitlementCatalog.MaxConnectedMailboxes, tier.Mailboxes),
            .. CampaignsEntitlementCatalog.For(tier.Campaigns, concurrentRuns: 2),
            Int(ClientAccessEntitlementCatalog.MaxPortalAccounts, tier.PortalAccounts),
        ];

    private static EntitlementSeed Platform(string key)
    {
        foreach (var seed in EntitlementKeyCatalog.PlatformDefaults)
            if (seed.Key == key)
                return seed;
        throw new InvalidOperationException($"Platform key '{key}' is missing.");
    }

    private static EntitlementSeed Int(string key, int value) =>
        new(key, EntitlementValueType.Int, value.ToString(CultureInfo.InvariantCulture));

    private static EntitlementSeed Long(string key, long value) =>
        new(key, EntitlementValueType.Long, value.ToString(CultureInfo.InvariantCulture));

    // "True"/"False": mismo formato que el recálculo para las features (bool.ToString()).
    private static EntitlementSeed Flag(string key, bool value) =>
        new(key, EntitlementValueType.Bool, value.ToString());

    private static EntitlementSeed Unlimited(string key) =>
        new(key, EntitlementValueType.Int, EntitlementValue.UnlimitedLiteral);
}
