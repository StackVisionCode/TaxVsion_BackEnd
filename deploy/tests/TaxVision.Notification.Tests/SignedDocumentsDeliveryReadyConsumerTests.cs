using System.Security.Cryptography;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers.Signature;
using TaxVision.Notification.Application.Directory.Abstractions;
using TaxVision.Notification.Domain.Directory;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// Un solo correo por firmante con todos sus documentos firmados: enlaces a la página de entrega de
/// Signature (no a shares), correo confidencial, adjuntos si la oficina los pidió, y SMS si lo prefiere.
/// </summary>
public sealed class SignedDocumentsDeliveryReadyConsumerTests
{
    private const string Token = "plain-token-123";

    [Fact]
    public async Task One_confidential_email_lists_every_file_with_a_link_to_the_delivery_page()
    {
        var evt = Event(purpose: "Completed", items: 3, attachments: [Guid.NewGuid()]);
        var (gateway, scribe, sms) = (new Gateway(), new Scribe(), new Sms());

        await Handle(evt, gateway, scribe, sms);

        var email = Assert.Single(gateway.Queued);
        Assert.Equal("ana@example.com", email.To);
        Assert.Equal(SignatureTemplateCatalog.CompletedKey, email.TemplateKey);
        Assert.True(email.Confidential);
        Assert.Equal(evt.AttachmentFileIds, email.AttachmentFileIds);
        Assert.Equal("sig.request_completed.v1", scribe.EventKey);
        var links = Assert
            .IsAssignableFrom<IEnumerable<Dictionary<string, object?>>>(scribe.Variables["download_links"])
            .ToList();
        Assert.Equal(3, links.Count);
        Assert.All(
            links,
            link => Assert.StartsWith("https://office.taxproffice.com/d/plain-token-123?item=", (string)link["url"]!)
        );
        Assert.Equal("https://office.taxproffice.com/d/plain-token-123", scribe.Variables["delivery_url"]);
        Assert.Equal(true, scribe.Variables["has_attachments"]);
        Assert.Empty(sms.Sent);
    }

    [Fact]
    public async Task Completed_email_carries_the_office_verification_page_and_the_request_id()
    {
        var evt = Event(purpose: "Completed", items: 1) with { RequestReference = "SR-7K3M-9QXA" };
        var scribe = new Scribe();

        await Handle(evt, new Gateway(), scribe, new Sms());

        Assert.Equal("https://office.taxproffice.com/verify", scribe.Variables["verify_url"]);
        Assert.Equal("SR-7K3M-9QXA", scribe.Variables["request_reference"]);
    }

    [Fact]
    public async Task An_in_progress_copy_uses_the_partial_copy_template()
    {
        var (gateway, scribe) = (new Gateway(), new Scribe());

        await Handle(Event(purpose: "PartialCopy", items: 1), gateway, scribe, new Sms());

        Assert.Equal(SignatureTemplateCatalog.PartialCopyKey, Assert.Single(gateway.Queued).TemplateKey);
        Assert.Equal("sig.partial_copy_ready.v1", scribe.EventKey);
        Assert.Equal(2, scribe.Variables["total_signers"]);
    }

    /// <summary>Fase 5: la hora de firma sale del evento (no de cuándo lo procesa Notification) y viaja tipada, en el idioma del firmante.</summary>
    [Fact]
    public async Task The_copy_says_when_the_signer_actually_signed_in_their_language()
    {
        var (gateway, scribe) = (new Gateway(), new Scribe());
        var signedAt = new DateTime(2026, 11, 18, 14, 0, 0, DateTimeKind.Utc);

        await Handle(Event(purpose: "PartialCopy", items: 1, signedAt: signedAt), gateway, scribe, new Sms());

        var signed = Assert.IsAssignableFrom<IDictionary<string, object?>>(scribe.Variables["signed_at"]);
        Assert.Equal("2026-11-18T14:00:00.0000000Z", signed["$instant"]);
        Assert.Contains(
            "$instant",
            Assert.IsAssignableFrom<IDictionary<string, object?>>(scribe.Variables["expires_at"]).Keys
        );
        Assert.Equal("En", scribe.Reader?.Locale);
    }

    [Fact]
    public async Task A_signer_who_prefers_sms_gets_one_sms_with_the_page_link_and_no_email()
    {
        var (gateway, sms) = (new Gateway(), new Sms());

        await Handle(Event(purpose: "Completed", items: 2, preferSms: true), gateway, new Scribe(), sms);

        Assert.Empty(gateway.Queued);
        Assert.Contains("https://office.taxproffice.com/d/plain-token-123", Assert.Single(sms.Sent));
    }

    [Fact]
    public async Task A_token_bound_to_another_delivery_is_never_sent()
    {
        var evt = Event(purpose: "Completed", items: 1) with { DeliveryId = Guid.NewGuid() };
        var gateway = new Gateway();

        await Handle(evt, gateway, new Scribe(), new Sms());

        Assert.Empty(gateway.Queued);
    }

    [Fact]
    public async Task Transient_keyring_failure_is_retried()
    {
        var gateway = new Gateway();

        await Assert.ThrowsAsync<IOException>(() =>
            Handle(
                Event(purpose: "Completed", items: 1),
                gateway,
                new Scribe(),
                new Sms(),
                new Codec(new IOException("keyring"))
            )
        );

        Assert.Empty(gateway.Queued);
    }

    [Fact]
    public async Task Tampered_payload_is_dropped()
    {
        var gateway = new Gateway();

        await Handle(
            Event(purpose: "Completed", items: 1),
            gateway,
            new Scribe(),
            new Sms(),
            new Codec(new CryptographicException("tampered"))
        );

        Assert.Empty(gateway.Queued);
    }

    [Fact]
    public async Task A_customer_with_the_email_off_gets_nothing()
    {
        var customerId = Guid.NewGuid();
        var (gateway, sms) = (new Gateway(), new Sms());

        await Handle(
            Event(purpose: "Completed", items: 1, customerId: customerId),
            gateway,
            new Scribe(),
            sms,
            policies: new Policies(customerId, emailEnabled: false, smsEnabled: true)
        );

        Assert.Empty(gateway.Queued);
        Assert.Empty(sms.Sent);
    }

    [Fact]
    public async Task A_customer_with_the_sms_off_gets_nothing()
    {
        var customerId = Guid.NewGuid();
        var (gateway, sms) = (new Gateway(), new Sms());

        await Handle(
            Event(purpose: "Completed", items: 1, preferSms: true, customerId: customerId),
            gateway,
            new Scribe(),
            sms,
            policies: new Policies(customerId, emailEnabled: true, smsEnabled: false)
        );

        Assert.Empty(gateway.Queued);
        Assert.Empty(sms.Sent);
    }

    [Fact]
    public async Task A_customer_with_an_active_portal_gets_the_portal_link()
    {
        var customerId = Guid.NewGuid();
        var scribe = new Scribe();

        await Handle(
            Event(purpose: "Completed", items: 1, customerId: customerId) with
            {
                AvailableInClientPortal = true,
            },
            new Gateway(),
            scribe,
            new Sms(),
            resolver: new PortalResolver()
        );

        Assert.StartsWith("https://office.taxproffice.com/", (string)scribe.Variables["portal_url"]!);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Without_files_in_the_portal_or_a_portal_account_there_is_no_portal_link(
        bool availableInPortal,
        bool hasPortalAccount
    )
    {
        var scribe = new Scribe();

        await Handle(
            Event(purpose: "Completed", items: 1, customerId: Guid.NewGuid()) with
            {
                AvailableInClientPortal = availableInPortal,
            },
            new Gateway(),
            scribe,
            new Sms(),
            resolver: hasPortalAccount ? new PortalResolver() : NoPortalRecipientResolver.Instance
        );

        Assert.Null(scribe.Variables["portal_url"]);
    }

    // ------------------------------------------------------------------

    [Fact]
    public async Task Sms_leaves_an_audit_row()
    {
        var (sms, logs) = (new Sms(), new RecordingNotificationLogs());

        await Handle(
            Event(purpose: "Completed", items: 1, preferSms: true),
            new Gateway(),
            new Scribe(),
            sms,
            logs: logs
        );

        var log = Assert.Single(logs.Logs);
        Assert.Equal(NotificationChannel.Sms, log.Channel);
        Assert.Equal("sig.signed_documents_ready.sms", log.Kind);
        Assert.Equal("+15550001111", log.Recipient);
        // Ni el cuerpo ni el enlace con su token quedan en el registro.
        Assert.DoesNotContain("plain-token", log.Subject);
        Assert.Single(sms.Sent);
    }

    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid DeliveryId = Guid.NewGuid();

    private static SignedDocumentsDeliveryReadyIntegrationEvent Event(
        string purpose,
        int items,
        IReadOnlyList<Guid>? attachments = null,
        bool preferSms = false,
        Guid? customerId = null,
        DateTime? signedAt = null
    ) =>
        new()
        {
            TenantId = TenantId,
            CorrelationId = "delivery",
            SignatureRequestId = Guid.NewGuid(),
            DeliveryId = DeliveryId,
            Purpose = purpose,
            Signer = new SignerContactSnapshot(
                Guid.NewGuid(),
                "ana@example.com",
                "Ana Perez",
                "En",
                1,
                customerId,
                preferSms ? "+15550001111" : null,
                preferSms ? "Sms" : "Email"
            ),
            Items = Enumerable
                .Range(1, items)
                .Select(index => new DeliveryItemDescriptor(Guid.NewGuid(), $"Document {index}", "SignedDocument"))
                .ToList(),
            ExpiresAtUtc = DateTime.UtcNow.AddDays(30),
            ProtectedToken = new Codec().Protect(
                SignatureDeliveryPayloadSchemas.DeliveryLink,
                SignatureDeliveryPayloadSchemas.BindingFor(TenantId, DeliveryId),
                new SignatureDeliveryLinkPayload(Token)
            ),
            AttachmentFileIds = attachments ?? [],
            CompletedAtUtc = DateTime.UtcNow,
            SignedAtUtc = signedAt,
            TotalSignersCount = 2,
        };

    private static Task Handle(
        SignedDocumentsDeliveryReadyIntegrationEvent evt,
        Gateway gateway,
        Scribe scribe,
        Sms sms,
        Codec? codec = null,
        ICustomerContactPolicyRepository? policies = null,
        IRecipientResolver? resolver = null,
        RecordingNotificationLogs? logs = null
    ) =>
        SignedDocumentsDeliveryReadyConsumer.Handle(
            evt,
            new SignedDeliveryLinkResolver(
                codec ?? new Codec(),
                policies ?? new AllowAllContactPolicyRepository(),
                resolver ?? NoPortalRecipientResolver.Instance,
                Options.Create(new PortalOptions()),
                new Host(),
                NullLogger<SignedDeliveryLinkResolver>.Instance
            ),
            gateway,
            scribe,
            new NotificationDispatcherHarness(smsSender: sms, logs: logs).Dispatcher,
            TestPlatform.Settings,
            new Correlation(),
            CancellationToken.None
        );

    // unprotectFailure simula un fallo del anillo de claves o un payload adulterado.
    private sealed class Codec(Exception? unprotectFailure = null) : IProtectedPayloadCodec
    {
        public ProtectedPayload Protect<T>(string schema, ProtectedPayloadBinding binding, T content) =>
            new()
            {
                Cipher =
                    $"{binding.TenantId:N}|{binding.IdempotencyKey}|{System.Text.Json.JsonSerializer.Serialize(content)}",
                KeyVersion = 1,
                Schema = schema,
            };

        public T Unprotect<T>(ProtectedPayload payload, string expectedSchema, ProtectedPayloadBinding expectedBinding)
        {
            if (unprotectFailure is not null)
                throw unprotectFailure;
            var parts = payload.Cipher.Split('|', 3);
            if (
                payload.Schema != expectedSchema
                || parts[0] != expectedBinding.TenantId.ToString("N")
                || parts[1] != expectedBinding.IdempotencyKey
            )
                throw new CryptographicException("Binding mismatch.");
            return System.Text.Json.JsonSerializer.Deserialize<T>(parts[2])!;
        }
    }

    private sealed class Gateway : IEmailDispatchGateway
    {
        public List<EmailDispatchRequest> Queued { get; } = [];

        public Task<EmailDispatchResult> QueueEmailAsync(EmailDispatchRequest request, CancellationToken ct = default)
        {
            Queued.Add(request);
            return Task.FromResult(
                new EmailDispatchResult(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    NotificationDispatchAttemptStatus.Queued,
                    null,
                    null
                )
            );
        }
    }

    private sealed class Scribe : IScribeRenderClient, IScribeReaderRenderClient
    {
        public ScribeReader? Reader { get; private set; }

        public Task<Result<ScribeRenderedEmail>> RenderForReaderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            ScribeRenderAudience audience,
            ScribeReader reader,
            CancellationToken ct = default
        )
        {
            Reader = reader;
            return RenderAsync(eventKey, tenantId, variables, ct);
        }

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            ScribeRenderAudience audience,
            CancellationToken ct = default
        ) => RenderAsync(eventKey, tenantId, variables, ct);

        public string? EventKey { get; private set; }
        public IReadOnlyDictionary<string, object?> Variables { get; private set; } = new Dictionary<string, object?>();

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        )
        {
            EventKey = eventKey;
            Variables = variables;
            return Task.FromResult(Result.Success(new ScribeRenderedEmail("Subject", "<p>Body</p>", "Body")));
        }

        public Task<Result<ScribeRenderedText>> RenderTextAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class Sms : ISmsSender
    {
        public List<string> Sent { get; } = [];

        public Task<Result> SendAsync(
            string phoneNumber,
            string text,
            CancellationToken ct,
            string? templateKey,
            string? idempotencyToken,
            string? sourceRef = null
        )
        {
            Sent.Add(text);
            return Task.FromResult(Result.Success());
        }
    }

    private sealed class Policies(Guid customerId, bool emailEnabled, bool smsEnabled)
        : ICustomerContactPolicyRepository
    {
        public Task<CustomerContactPolicyProjection?> GetByCustomerIdAsync(
            Guid tenantId,
            Guid id,
            CancellationToken ct = default
        ) =>
            Task.FromResult<CustomerContactPolicyProjection?>(
                id == customerId ? CustomerContactPolicyProjection.Create(tenantId, id, emailEnabled, smsEnabled) : null
            );

        public Task AddAsync(CustomerContactPolicyProjection row, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class PortalResolver : IRecipientResolver
    {
        public Task<IReadOnlyList<Guid>> ResolveAsync(ByPermission audience, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<Result<IReadOnlyList<Guid>>> ResolveAsync(
            NotificationAudience audience,
            RecipientValidation validation,
            CancellationToken ct = default
        ) => Task.FromResult(Result.Success<IReadOnlyList<Guid>>([Guid.NewGuid()]));
    }

    private sealed class Host : ITenantHostResolver
    {
        public Task<string> ResolveRequiredHostAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult("office.taxproffice.com");

        public Task<string?> ResolveHostAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<string?>("office.taxproffice.com");
    }

    private sealed class Correlation : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = "test";

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
