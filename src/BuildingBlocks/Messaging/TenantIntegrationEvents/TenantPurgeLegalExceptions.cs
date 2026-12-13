namespace BuildingBlocks.Messaging.TenantIntegrationEvents;

/// <summary>Datos que un servicio conserva al purgar una oficina, por obligación legal (decisión del dueño, F5).</summary>
public sealed record TenantPurgeLegalException(
    string Code,
    string Service,
    IReadOnlyList<string> Tables,
    string Reason
);

/// <summary>
/// V2-F5-L10: excepciones legales fijas de la purga. Cambiarlas es decisión del dueño y la fija
/// <c>TenantPurgeParticipantsTests.Legal_exceptions_are_fixed</c>. Fuera de esta lista, cada participante borra todo lo
/// de la oficina.
/// </summary>
public static class TenantPurgeLegalExceptions
{
    /// <summary>Facturas y cobros de TaxOffix a la oficina.</summary>
    public const string TaxOffixInvoices = "taxoffix_invoices";

    /// <summary>Recibos SaaS y de alta que TaxOffix emitió a la oficina, con su PDF.</summary>
    public const string TaxOffixSaasReceipts = "taxoffix_saas_receipts";

    /// <summary>Auditoría de operadores de plataforma (la oficina va en <c>TargetTenantId</c>).</summary>
    public const string OperatorAudit = "operator_audit";

    /// <summary>Registro de incidentes de seguridad (V2-F3-L07: solo id de oficina y conteos).</summary>
    public const string SecurityIncidentRegister = "security_incident_register";

    /// <summary>Registros legales de la oficina: bajas de contacto, consentimientos, firmas, dinero y DMCA.</summary>
    public const string LegalRecords = "legal_records";

    /// <summary>Auditoría de la oficina (decisión del dueño, purga a 12 meses: se conserva).</summary>
    public const string OfficeAuditRecords = "office_audit_records";

    public static IReadOnlyList<TenantPurgeLegalException> All { get; } =
    [
        new(
            TaxOffixInvoices,
            "PaymentApp",
            [
                "SaaSPayments",
                "SaaSPaymentLines",
                "SaaSPaymentPromotions",
                "SaaSPaymentAttempts",
                "RefundRequests",
                "RefundLines",
                "PaymentAuditEntries",
            ],
            "Charges, refunds and their audit for what TaxOffix billed the office."
        ),
        new(
            TaxOffixInvoices,
            "Billing",
            ["ArchivedPlatformInvoices"],
            "Archived onboarding invoices (ONB series) that TaxOffix issued to the office."
        ),
        new(
            TaxOffixSaasReceipts,
            "Documents",
            ["DocumentGenerations"],
            "Only rows with DocumentType SaaSReceipt or OnboardingReceipt."
        ),
        new(
            TaxOffixSaasReceipts,
            "CloudStorage",
            ["Files"],
            "Only the PDF files of the retained receipts and invoices of TaxOffix to the office."
        ),
        new(OperatorAudit, "Auth", ["PlatformAuditEntries"], "Append-only audit of platform operators."),
        new(
            SecurityIncidentRegister,
            "Auth",
            [
                "SecurityIncidents",
                "SecurityIncidentOffices",
                "SecurityIncidentNotices",
                "OperatorAttestations",
                "EmergencyAccessGrants",
            ],
            "Security incident register: office id and counts only."
        ),
        new(
            LegalRecords,
            "Sms",
            ["smsOptOuts"],
            "Text message opt-outs, kept as proof that the number asked not to be texted (TCPA)."
        ),
        new(
            LegalRecords,
            "Postmaster",
            ["SuppressionListEntries"],
            "Email suppressions (bounces, complaints and unsubscribes), kept so the address is never mailed again."
        ),
        new(
            LegalRecords,
            "Campaigns",
            ["EmailUnsubscribes", "MarketingConsents"],
            "Campaign unsubscribes, kept as proof of the opt-out (CAN-SPAM), and marketing consent proof (destination, "
                + "date, source and text only) for the years set by the platform (TCPA)."
        ),
        new(
            LegalRecords,
            "Signature",
            ["SignatureAuditEvents", "ConsentEvents"],
            "E-signature audit trail and electronic records consent (ESIGN/UETA)."
        ),
        new(LegalRecords, "Wallet", ["LedgerEntries"], "Money movements of the office's wallet (financial records)."),
        new(
            LegalRecords,
            "CloudStorage",
            ["CloudStorageDmcaNotices", "Files"],
            "DMCA notices, and only the files under legal hold."
        ),
        new(LegalRecords, "Tasks", ["FormConsentRecords"], "Consents that clients accepted on the office's forms."),
        new(
            LegalRecords,
            "Subscription",
            ["TenantPaymentMandates"],
            "Payment authorizations that the office signed for TaxOffix charges."
        ),
        new(OfficeAuditRecords, "Tenant", ["EfinRevealRecords"], "Who revealed the office's EFIN and when."),
        new(OfficeAuditRecords, "PaymentClient", ["PaymentAuditEntries"], "Audit of the office's client payments."),
        new(
            OfficeAuditRecords,
            "Correspondence",
            ["CorrespondenceAuditLogs"],
            "Audit of the office's email mailbox actions."
        ),
        new(OfficeAuditRecords, "Growth", ["audit.AuditEntries"], "Audit of the office's codes and referrals."),
        new(
            OfficeAuditRecords,
            "Auth",
            ["TenantTermsAcceptances", "UserTermsAcceptances"],
            "Who accepted the terms of service for the office and their own terms, and when."
        ),
        new(
            OfficeAuditRecords,
            "Communication",
            ["RecordingConsentEvent"],
            "Recording consent answers of meeting and call participants."
        ),
    ];

    /// <summary>Códigos que puede conservar un servicio (vacío = lo borra todo).</summary>
    public static IReadOnlyList<string> CodesFor(string service) =>
        All.Where(e => string.Equals(e.Service, service, StringComparison.Ordinal))
            .Select(e => e.Code)
            .Distinct()
            .ToArray();
}
