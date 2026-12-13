using BuildingBlocks.Messaging.TenantIntegrationEvents;
using TaxVision.Tenant.Application.Purge;

namespace TaxVision.Tenant.Tests.Application.Purge;

/// <summary>
/// V2-F5-L10: quién participa en la purga y qué se conserva por ley. Cambiar una excepción legal es una decisión del
/// dueño: esta prueba la fija.
/// </summary>
public sealed class TenantPurgeParticipantsTests
{
    // Sin base propia: no guardan datos de oficinas.
    private static readonly string[] StatelessWorkers =
    [
        "CommunicationRecorder",
        "CommunicationTranscriptWorker",
        "ContentScanner",
    ];

    [Fact]
    public void Legal_exceptions_are_fixed()
    {
        var exceptions = TenantPurgeLegalExceptions
            .All.Select(e => $"{e.Code}|{e.Service}|{string.Join(",", e.Tables)}")
            .ToArray();

        Assert.Equal(
            [
                "taxoffix_invoices|PaymentApp|SaaSPayments,SaaSPaymentLines,SaaSPaymentPromotions,SaaSPaymentAttempts,RefundRequests,RefundLines,PaymentAuditEntries",
                "taxoffix_invoices|Billing|ArchivedPlatformInvoices",
                "taxoffix_saas_receipts|Documents|DocumentGenerations",
                "taxoffix_saas_receipts|CloudStorage|Files",
                "operator_audit|Auth|PlatformAuditEntries",
                "security_incident_register|Auth|SecurityIncidents,SecurityIncidentOffices,SecurityIncidentNotices,OperatorAttestations,EmergencyAccessGrants",
                // Decisión del dueño (purga a 12 meses): se conservan los registros legales y de auditoría.
                "legal_records|Sms|smsOptOuts",
                "legal_records|Postmaster|SuppressionListEntries",
                "legal_records|Campaigns|EmailUnsubscribes,MarketingConsents",
                "legal_records|Signature|SignatureAuditEvents,ConsentEvents",
                "legal_records|Wallet|LedgerEntries",
                "legal_records|CloudStorage|CloudStorageDmcaNotices,Files",
                "legal_records|Tasks|FormConsentRecords",
                "legal_records|Subscription|TenantPaymentMandates",
                "office_audit_records|Tenant|EfinRevealRecords",
                "office_audit_records|PaymentClient|PaymentAuditEntries",
                "office_audit_records|Correspondence|CorrespondenceAuditLogs",
                "office_audit_records|Growth|audit.AuditEntries",
                "office_audit_records|Auth|TenantTermsAcceptances,UserTermsAcceptances",
                "office_audit_records|Communication|RecordingConsentEvent",
            ],
            exceptions
        );
        Assert.Equal(
            [
                TenantPurgeLegalExceptions.OperatorAudit,
                TenantPurgeLegalExceptions.SecurityIncidentRegister,
                "office_audit_records",
            ],
            TenantPurgeLegalExceptions.CodesFor("Auth")
        );
        Assert.Equal(
            [TenantPurgeLegalExceptions.TaxOffixSaasReceipts, "legal_records"],
            TenantPurgeLegalExceptions.CodesFor("CloudStorage")
        );
        Assert.Empty(TenantPurgeLegalExceptions.CodesFor("Customer"));
    }

    [Fact]
    public void Every_service_with_office_data_participates()
    {
        var services = Directory
            .GetDirectories(Path.Combine(RepositoryRoot(), "src", "Services"))
            .Select(Path.GetFileName)
            .Where(name => !StatelessWorkers.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(services, TenantPurgeParticipants.Services.Order(StringComparer.Ordinal).ToArray());
        Assert.All(TenantPurgeLegalExceptions.All, e => Assert.Contains(e.Service, TenantPurgeParticipants.Services));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
