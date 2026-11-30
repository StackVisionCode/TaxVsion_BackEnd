using BuildingBlocks.Common;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>Oficina de prueba para los avisos a sus administradores: dueño y quien tiene el permiso de la audiencia.</summary>
internal sealed class OfficeAdminAlertTestKit(string adminPermission)
{
    public static readonly Guid Office = Guid.Parse("20000000-0000-0000-0000-000000000009");
    public static readonly Guid Owner = Guid.Parse("11111111-1111-4111-8111-111111111191");
    public static readonly Guid Admin = Guid.Parse("11111111-1111-4111-8111-111111111192");

    private NotificationDispatcherHarness? dispatcher;

    public RecordingEmailGateway Gateway { get; } = new();
    public NotificationDispatcherHarness Dispatcher => dispatcher ??= new(emailGateway: Gateway);
    public RecordingScribeRenderClient Scribe { get; } = new();
    public FixedRecipientLocale Locales { get; } = FixedRecipientLocale.English;
    public IRecipientResolver Resolver => new OfficeResolver(adminPermission);
    public IUserEmailResolver Emails { get; } = new OfficeEmails();
    public ITenantHostResolver Hosts { get; } = new FakeTenantHostResolver("acme.taxoffix.io");
    public ICorrelationContext Correlation { get; } = new PassThroughCorrelation();

    public IReadOnlyList<InAppNotificationRequestedIntegrationEvent> InAppRows =>
        Dispatcher.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>().ToArray();

    private sealed class OfficeResolver(string adminPermission) : IRecipientResolver
    {
        public Task<IReadOnlyList<Guid>> ResolveAsync(ByPermission audience, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<Result<IReadOnlyList<Guid>>> ResolveAsync(
            NotificationAudience audience,
            RecipientValidation validation,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                Result.Success<IReadOnlyList<Guid>>(
                    audience switch
                    {
                        TenantOwnerAudience { TenantId: var tenant } when tenant == Office => [Owner],
                        ByPermission { PermissionCode: var code, TenantId: var tenant }
                            when code == adminPermission && tenant == Office => [Owner, Admin],
                        _ => [],
                    }
                )
            );
    }

    private sealed class OfficeEmails : IUserEmailResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult<string?>(
                userId == Owner ? "owner@office.test"
                : userId == Admin ? "admin@office.test"
                : null
            );
    }

    private sealed class PassThroughCorrelation : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = string.Empty;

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
