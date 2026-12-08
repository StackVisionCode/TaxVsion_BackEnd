using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using BuildingBlocks.Messaging.EmailIntegrationEvents;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Application.Consumers.Communication;
using TaxVision.Notification.Application.Consumers.Signature;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// Baseline smoke suite exigida por Notifications Fase 0 (Notifications_Service_Responsibility_Cleanup_Plan §36).
/// Se actualiza en Fase 3: los consumers de email ahora reciben <see cref="IEmailDispatchGateway"/> en vez de
/// <see cref="NotificationDispatcher"/>. El comportamiento observable a nivel de aggregate es idéntico
/// (NotificationLog + attempt) — desde 2026-10-02 el único gateway es EventBased: encola y publica
/// hacia Postmaster, y el Sent real lo escribe el callback, así que el status observable es Queued.
///
/// <para>
/// Alcance: fake-based unit tests que invocan directamente el método Handle de cada consumer
/// estático. Ver Baseline_Snapshot.md §9 para la limitación honesta.
/// </para>
/// </summary>
public sealed class BaselineSmokeTests
{
    [Fact]
    public async Task PasswordReset_Consumer_Invokes_Gateway_And_Records_Sent()
    {
        var publisher = new RecordingIntegrationEventPublisher();
        var logRepo = new RecordingNotificationLogRepository();
        var uow = new NoOpUnitOfWork();
        var gateway = new EventBasedEmailDispatchGateway(
            publisher,
            logRepo,
            uow,
            TestDeliveryGates.Open(),
            NullLogger<EventBasedEmailDispatchGateway>.Instance
        );
        var portal = Options.Create(new PortalOptions { BaseUrl = "https://app.test" });
        var correlation = new NoOpCorrelationContext();
        var scribeClient = new FakeScribeRenderClient();

        var evt = new PasswordResetRequestedIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            Email = "user@test.com",
            RawToken = "raw-token-123",
            ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
        };

        await PasswordResetRequestedConsumer.Handle(
            evt,
            gateway,
            scribeClient,
            portal,
            TestPlatform.Settings,
            new FakeTenantHostResolver("acme.taxoffix.test"),
            new AuthAccountTokenReader(
                new NoProtectedPayloadCodec(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthAccountTokenReader>.Instance
            ),
            FixedRecipientLocale.English,
            correlation,
            CancellationToken.None
        );

        // El enlace lleva token: va directo a la cola de Postmaster, no al fanout (NOT-04).
        Assert.Empty(publisher.Published);
        var sent = Assert.Single(publisher.SentToQueue);
        Assert.Equal(EventBasedEmailDispatchGateway.PostmasterQueue, sent.Queue);
        var request = Assert.IsType<NotificationsEmailSendRequestedIntegrationEvent>(sent.Message);
        Assert.Equal("user@test.com", request.To);
        Assert.Single(logRepo.Logs);
        var log = logRepo.Logs[0];
        Assert.Equal(NotificationChannel.Email, log.Channel);
        // Pending, no Sent: desde que Postmaster es el único transporte, el gateway encola y el
        // Sent real lo escribe el callback de Postmaster (PostmasterOutboundEmailCallbackConsumers).
        Assert.Equal(NotificationStatus.Pending, log.Status);
        Assert.Single(log.Attempts);
        Assert.Equal(NotificationDispatchAttemptStatus.Queued, log.Attempts.First().Status);
        Assert.Equal(evt.TenantId, log.TenantId);
        Assert.Equal(1, uow.SaveCount);
    }

    [Fact]
    public async Task SignerInvited_Consumer_Invokes_Gateway_And_Records_Sent()
    {
        var publisher = new RecordingIntegrationEventPublisher();
        var logRepo = new RecordingNotificationLogRepository();
        var uow = new NoOpUnitOfWork();
        var gateway = new EventBasedEmailDispatchGateway(
            publisher,
            logRepo,
            uow,
            TestDeliveryGates.Open(),
            NullLogger<EventBasedEmailDispatchGateway>.Instance
        );
        var correlation = new NoOpCorrelationContext();
        var scribeClient = new FakeScribeRenderClient();

        var evt = new SignerInvitedIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            SignatureRequestId = Guid.NewGuid(),
            SignerId = Guid.NewGuid(),
            Email = "signer@customer.com",
            FullName = "Ada Lovelace",
            Order = 1,
            Language = "En",
            PublicToken = "abc",
            ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
            RevocationEpoch = 0,
            RequiresConsent = false,
            RequiresSequentialSigning = false,
        };

        var harness = new NotificationDispatcherHarness(emailGateway: gateway);
        await SignerInvitedConsumer.Handle(
            evt,
            scribeClient,
            harness.Dispatcher,
            NoPortalRecipientResolver.Instance,
            FixedRecipientLocale.English,
            Options.Create(new PortalOptions { BaseUrl = "https://app.test" }),
            TestPlatform.Settings,
            new FakeTenantHostResolver(),
            correlation,
            NullLogger<SignerInvitedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<NotificationsEmailSendRequestedIntegrationEvent>(
            Assert.Single(publisher.Published)
        );
        Assert.Equal("signer@customer.com", request.To);
        Assert.Single(logRepo.Logs);
        var log = logRepo.Logs[0];
        Assert.Equal(NotificationChannel.Email, log.Channel);
        // Pending, no Sent: desde que Postmaster es el único transporte, el gateway encola y el
        // Sent real lo escribe el callback de Postmaster (PostmasterOutboundEmailCallbackConsumers).
        Assert.Equal(NotificationStatus.Pending, log.Status);
        Assert.Single(log.Attempts);
        Assert.Equal(NotificationDispatchAttemptStatus.Queued, log.Attempts.First().Status);
        Assert.Equal(evt.TenantId, log.TenantId);
        Assert.Equal(1, uow.SaveCount);
    }

    [Fact]
    public async Task MeetingRecordingReady_Consumer_Records_InApp_NotificationLog()
    {
        var logRepo = new RecordingNotificationLogRepository();
        var uow = new NoOpUnitOfWork();
        var correlation = new NoOpCorrelationContext();
        var dispatcher = TestDispatchers.Create(
            NoOpSmsSender.Instance,
            NoOpPushSender.Instance,
            EmptyPushDeviceTokenRepository.Instance,
            logRepo,
            TestDeliveryGates.For(
                AlwaysEnabledUserNotificationPreferenceRepository.Instance,
                new InMemoryUserEmailDirectoryRepository()
            ),
            new TaxVision.Notification.Tests.TestDoubles.CapturingIntegrationEventPublisher(),
            uow,
            new NoOpNotificationDispatchMetrics(),
            new TaxVision.Notification.Tests.TestDoubles.InlinePushAttemptRecorder()
        );

        var meetingId = Guid.NewGuid();
        var evt = new MeetingRecordingReadyIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            MeetingId = meetingId,
            RecordingFileId = Guid.NewGuid(),
            DurationSeconds = 1800,
            ParticipantCount = 3,
            ReadyAtUtc = DateTime.UtcNow,
            HostUserId = Guid.NewGuid(),
        };

        // Sin correo ni dispositivos: queda solo el aviso en la app.
        await MeetingRecordingReadyConsumer.Handle(
            evt,
            dispatcher,
            new NoAddress(),
            new FakeTenantHostResolver("office.example.com"),
            Microsoft.Extensions.Options.Options.Create(new PortalOptions()),
            correlation,
            CancellationToken.None
        );

        Assert.Single(logRepo.Logs);
        var log = logRepo.Logs[0];
        Assert.Equal(NotificationChannel.InApp, log.Channel);
        Assert.Equal(NotificationStatus.Sent, log.Status);
        Assert.Equal($"user:{evt.HostUserId:N}", log.Recipient);
        Assert.Equal(evt.TenantId, log.TenantId);
        Assert.Equal(1, uow.SaveCount);
    }

    [Fact]
    public async Task MeetingRecordingFailed_Consumer_Records_InApp_NotificationLog_For_Host()
    {
        var logRepo = new RecordingNotificationLogRepository();
        var uow = new NoOpUnitOfWork();
        var correlation = new NoOpCorrelationContext();
        var dispatcher = TestDispatchers.Create(
            NoOpSmsSender.Instance,
            NoOpPushSender.Instance,
            EmptyPushDeviceTokenRepository.Instance,
            logRepo,
            TestDeliveryGates.For(
                AlwaysEnabledUserNotificationPreferenceRepository.Instance,
                new InMemoryUserEmailDirectoryRepository()
            ),
            new TaxVision.Notification.Tests.TestDoubles.CapturingIntegrationEventPublisher(),
            uow,
            new NoOpNotificationDispatchMetrics(),
            new TaxVision.Notification.Tests.TestDoubles.InlinePushAttemptRecorder()
        );

        var evt = new MeetingRecordingFailedIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            MeetingId = Guid.NewGuid(),
            Reason = "ConsentTimeout",
            FailedAtUtc = DateTime.UtcNow,
            HostUserId = Guid.NewGuid(),
        };

        await MeetingRecordingFailedConsumer.Handle(evt, dispatcher, correlation, CancellationToken.None);

        Assert.Single(logRepo.Logs);
        var log = logRepo.Logs[0];
        Assert.Equal(NotificationChannel.InApp, log.Channel);
        Assert.Equal($"user:{evt.HostUserId:N}", log.Recipient);
        Assert.Equal(evt.TenantId, log.TenantId);
        Assert.Equal(1, uow.SaveCount);
    }

    [Fact]
    public async Task CallRecordingReady_Consumer_Records_InApp_NotificationLog_For_Both_Participants()
    {
        var logRepo = new RecordingNotificationLogRepository();
        var uow = new NoOpUnitOfWork();
        var correlation = new NoOpCorrelationContext();
        var dispatcher = TestDispatchers.Create(
            NoOpSmsSender.Instance,
            NoOpPushSender.Instance,
            EmptyPushDeviceTokenRepository.Instance,
            logRepo,
            TestDeliveryGates.For(
                AlwaysEnabledUserNotificationPreferenceRepository.Instance,
                new InMemoryUserEmailDirectoryRepository()
            ),
            new TaxVision.Notification.Tests.TestDoubles.CapturingIntegrationEventPublisher(),
            uow,
            new NoOpNotificationDispatchMetrics(),
            new TaxVision.Notification.Tests.TestDoubles.InlinePushAttemptRecorder()
        );

        var evt = new CallRecordingReadyIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            CallId = Guid.NewGuid(),
            RecordingFileId = Guid.NewGuid(),
            DurationSeconds = 120,
            ReadyAtUtc = DateTime.UtcNow,
            CallerUserId = Guid.NewGuid(),
            CalleeUserId = Guid.NewGuid(),
        };

        await CallRecordingReadyConsumer.Handle(evt, dispatcher, correlation, CancellationToken.None);

        Assert.Equal(2, logRepo.Logs.Count);
        Assert.Contains(logRepo.Logs, l => l.Recipient == $"user:{evt.CallerUserId:N}");
        Assert.Contains(logRepo.Logs, l => l.Recipient == $"user:{evt.CalleeUserId:N}");
        Assert.All(logRepo.Logs, l => Assert.Equal(NotificationChannel.InApp, l.Channel));
        Assert.All(logRepo.Logs, l => Assert.Equal(evt.TenantId, l.TenantId));
        Assert.Equal(2, uow.SaveCount);
    }

    [Fact]
    public async Task CallRecordingReady_Consumer_notifies_only_who_can_see_the_recording()
    {
        var logRepo = new RecordingNotificationLogRepository();
        var uow = new NoOpUnitOfWork();
        var correlation = new NoOpCorrelationContext();
        var dispatcher = TestDispatchers.Create(
            NoOpSmsSender.Instance,
            NoOpPushSender.Instance,
            EmptyPushDeviceTokenRepository.Instance,
            logRepo,
            TestDeliveryGates.For(
                AlwaysEnabledUserNotificationPreferenceRepository.Instance,
                new InMemoryUserEmailDirectoryRepository()
            ),
            new TaxVision.Notification.Tests.TestDoubles.CapturingIntegrationEventPublisher(),
            uow,
            new NoOpNotificationDispatchMetrics(),
            new TaxVision.Notification.Tests.TestDoubles.InlinePushAttemptRecorder()
        );

        var evt = new CallRecordingReadyIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            CallId = Guid.NewGuid(),
            RecordingFileId = Guid.NewGuid(),
            DurationSeconds = 120,
            ReadyAtUtc = DateTime.UtcNow,
            CallerUserId = Guid.NewGuid(),
            CalleeUserId = Guid.NewGuid(),
        };

        evt = evt with { NotifyUserIds = [evt.CallerUserId] };

        await CallRecordingReadyConsumer.Handle(evt, dispatcher, correlation, CancellationToken.None);

        var log = Assert.Single(logRepo.Logs);
        Assert.Equal($"user:{evt.CallerUserId:N}", log.Recipient);
    }

    [Fact]
    public async Task CallRecordingFailed_Consumer_Records_InApp_NotificationLog_For_Both_Participants()
    {
        var logRepo = new RecordingNotificationLogRepository();
        var uow = new NoOpUnitOfWork();
        var correlation = new NoOpCorrelationContext();
        var dispatcher = TestDispatchers.Create(
            NoOpSmsSender.Instance,
            NoOpPushSender.Instance,
            EmptyPushDeviceTokenRepository.Instance,
            logRepo,
            TestDeliveryGates.For(
                AlwaysEnabledUserNotificationPreferenceRepository.Instance,
                new InMemoryUserEmailDirectoryRepository()
            ),
            new TaxVision.Notification.Tests.TestDoubles.CapturingIntegrationEventPublisher(),
            uow,
            new NoOpNotificationDispatchMetrics(),
            new TaxVision.Notification.Tests.TestDoubles.InlinePushAttemptRecorder()
        );

        var evt = new CallRecordingFailedIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            CallId = Guid.NewGuid(),
            Reason = "ConsentTimeout",
            FailedAtUtc = DateTime.UtcNow,
            CallerUserId = Guid.NewGuid(),
            CalleeUserId = Guid.NewGuid(),
        };

        await CallRecordingFailedConsumer.Handle(evt, dispatcher, correlation, CancellationToken.None);

        Assert.Equal(2, logRepo.Logs.Count);
        Assert.Contains(logRepo.Logs, l => l.Recipient == $"user:{evt.CallerUserId:N}");
        Assert.Contains(logRepo.Logs, l => l.Recipient == $"user:{evt.CalleeUserId:N}");
        Assert.All(logRepo.Logs, l => Assert.Equal(NotificationChannel.InApp, l.Channel));
        Assert.All(logRepo.Logs, l => Assert.Equal(evt.TenantId, l.TenantId));
        Assert.Equal(2, uow.SaveCount);
    }

    // ------------------------------------------------------------------
    // Fakes deterministas
    // ------------------------------------------------------------------

    private sealed class FakeScribeRenderClient : IScribeRenderClient
    {
        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            ScribeRenderAudience audience,
            CancellationToken ct = default
        ) => RenderAsync(eventKey, tenantId, variables, ct);

        public Task<Result<ScribeRenderedText>> RenderTextAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => TestDoubles.ScribeTestDefaults.TextUnsupported();

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => Task.FromResult(Result.Success(new ScribeRenderedEmail("Test subject", "<p>Test body</p>", "Test body")));
    }

    private sealed class RecordingNotificationLogRepository : INotificationLogRepository
    {
        public Task<NotificationLog?> GetByRelatedEventAsync(
            Guid tenantId,
            Guid relatedEventId,
            string kind,
            NotificationChannel channel,
            string recipient,
            CancellationToken ct = default
        ) => Task.FromResult<NotificationLog?>(null);

        public List<NotificationLog> Logs { get; } = new();

        public Task AddAsync(NotificationLog log, CancellationToken ct = default)
        {
            Logs.Add(log);
            return Task.CompletedTask;
        }

        public Task<(IReadOnlyList<NotificationLog> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            NotificationStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult<(IReadOnlyList<NotificationLog>, int)>((Logs, Logs.Count));

        public Task<NotificationLog?> GetByRelatedEventIdAsync(
            Guid tenantId,
            Guid relatedEventId,
            string templateKey,
            string recipient,
            CancellationToken ct = default
        ) => Task.FromResult<NotificationLog?>(null);
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public int SaveCount { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            SaveCount++;
            return Task.FromResult(0);
        }
    }

    private sealed class NoOpCorrelationContext : ICorrelationContext
    {
        public string CorrelationId => "test-correlation";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new NoOpScope();

        private sealed class NoOpScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class NoOpSmsSender : ISmsSender
    {
        public static readonly NoOpSmsSender Instance = new();

        public Task<Result> SendAsync(
            string phoneNumber,
            string text,
            CancellationToken ct,
            string? templateKey,
            string? idempotencyToken,
            string? sourceRef = null
        ) => Task.FromResult(Result.Success());
    }

    private sealed class NoOpPushSender : IPushSender
    {
        public static readonly NoOpPushSender Instance = new();

        public Task<Result> SendAsync(PushMessage message, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());
    }

    private sealed class EmptyPushDeviceTokenRepository : IPushDeviceTokenRepository
    {
        public Task<int> RevokeForSessionAsync(
            Guid tenantId,
            Guid userId,
            Guid sessionId,
            CancellationToken ct = default
        ) => Task.FromResult(0);

        public Task<int> RevokeAllActiveForUserExceptSessionAsync(
            Guid tenantId,
            Guid userId,
            Guid? exceptSessionId,
            CancellationToken ct = default
        ) => Task.FromResult(0);

        public Task<int> DeactivateTokenInOtherTenantsAsync(
            string token,
            Guid exceptTenantId,
            CancellationToken ct = default
        ) => Task.FromResult(0);

        public Task<int> RevokeAllActiveForUserAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public static readonly EmptyPushDeviceTokenRepository Instance = new();

        public Task AddAsync(PushDeviceToken token, CancellationToken ct = default) => Task.CompletedTask;

        public Task<PushDeviceToken?> FindByTokenAsync(Guid tenantId, string token, CancellationToken ct = default) =>
            Task.FromResult<PushDeviceToken?>(null);

        public Task<PushDeviceToken?> GetAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
            Task.FromResult<PushDeviceToken?>(null);

        public Task<IReadOnlyList<PushDeviceToken>> ListActiveForUserAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<PushDeviceToken>>(Array.Empty<PushDeviceToken>());

        public Task RevokeAsync(Guid tenantId, Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Fase 5: sin filas, todo queda en el default opt-out (Enabled=true) — no cambia el comportamiento de estos tests preexistentes.</summary>
    private sealed class AlwaysEnabledUserNotificationPreferenceRepository : IUserNotificationPreferenceRepository
    {
        public static readonly AlwaysEnabledUserNotificationPreferenceRepository Instance = new();

        public Task<bool> IsEnabledAsync(
            Guid tenantId,
            Guid userId,
            NotificationCategory category,
            NotificationChannel channel,
            CancellationToken ct = default
        ) => Task.FromResult(true);

        public Task<UserNotificationPreference?> GetAsync(
            Guid tenantId,
            Guid userId,
            NotificationCategory category,
            NotificationChannel channel,
            CancellationToken ct = default
        ) => Task.FromResult<UserNotificationPreference?>(null);

        public Task<IReadOnlyList<UserNotificationPreference>> ListForUserAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserNotificationPreference>>(Array.Empty<UserNotificationPreference>());

        public Task AddAsync(UserNotificationPreference preference, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingIntegrationEventPublisher : IIntegrationEventPublisher
    {
        public List<object> Published { get; } = new();

        public Task PublishAsync<T>(T integrationEvent, CancellationToken ct = default)
            where T : class
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }

        public List<(string Queue, object Message)> SentToQueue { get; } = [];

        public Task SendToQueueAsync<T>(string queueName, T message, CancellationToken ct = default)
            where T : class
        {
            SentToQueue.Add((queueName, message));
            return Task.CompletedTask;
        }
    }

    private sealed class NoAddress : IUserEmailResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }
}
