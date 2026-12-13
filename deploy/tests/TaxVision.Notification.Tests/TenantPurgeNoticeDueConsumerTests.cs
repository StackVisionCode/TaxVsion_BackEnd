using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// V2-F5-L09: antes de purgar una oficina cerrada se avisa a su dueño, con la fecha de la purga. CP-11: sin dueño activo
/// van los administradores y, si tampoco hay, el correo de contacto de la oficina.
/// </summary>
public sealed class TenantPurgeNoticeDueConsumerTests
{
    private static readonly DateTime ClosedAt = new(2025, 12, 4, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Notifies_only_the_office_owner_with_the_purge_date()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Notice(TenantPurgeNoticeStages.Upcoming));

        var email = Assert.Single(kit.Gateway.Queued);
        Assert.Equal("owner@office.test", email.To);
        var render = Assert.Single(kit.Scribe.Renders);
        Assert.Equal(TenantPurgeNoticeDueConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(false, render.Variables["is_purge_day"]);
        Assert.NotNull(render.Variables["purge_date"]);
        var row = Assert.Single(kit.InAppRows);
        Assert.Equal(NotificationKinds.TenantPurgeNoticeDue, row.Kind);
        Assert.Equal(OfficeAdminAlertTestKit.Owner, row.RecipientUserId);
    }

    [Fact]
    public async Task Without_an_owner_the_administrators_get_it()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Notice(TenantPurgeNoticeStages.PurgeDay), new AdminsOnly());

        Assert.Equal(["admin@office.test"], kit.Gateway.Queued.Select(e => e.To));
        Assert.Equal(OfficeAdminAlertTestKit.Admin, Assert.Single(kit.InAppRows).RecipientUserId);
    }

    [Fact]
    public async Task Without_owner_or_administrators_the_office_email_gets_it()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");
        var evt = Notice(TenantPurgeNoticeStages.Upcoming) with { FallbackEmail = "contact@office.test" };

        await HandleAsync(kit, evt, new Nobody());

        var email = Assert.Single(kit.Gateway.Queued);
        Assert.Equal("contact@office.test", email.To);
        Assert.Equal(TenantPurgeNoticeDueConsumer.EmailEventKey, Assert.Single(kit.Scribe.Renders).EventKey);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public async Task Without_anyone_or_an_office_email_nothing_is_sent()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Notice(TenantPurgeNoticeStages.Upcoming), new Nobody());

        Assert.Empty(kit.Gateway.Queued);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData(null)]
    public async Task Unknown_stage_or_platform_office_gets_nothing(string? stage)
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");
        var evt = stage is null
            ? Notice(TenantPurgeNoticeStages.PurgeDay) with
            {
                OfficeTenantId = PlatformTenant.Id,
            }
            : Notice(stage);

        await HandleAsync(kit, evt);

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_owner_notice_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.TenantPurgeNoticeDue);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.TenantPurgeNoticeDue, "es", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.TenantPurgeNoticeDue, "en", out _));
    }

    [Theory]
    [InlineData("en", "except the records we must keep by law", "all of its data")]
    [InlineData("es", "salvo los registros que debemos conservar por ley", "todos sus datos")]
    public void In_app_notice_names_what_is_kept_by_law(string language, string kept, string everything)
    {
        // CP-04: la campana dice lo mismo que el correo: se conserva lo que exige la ley.
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.TenantPurgeNoticeDue, language, out var copy));

        Assert.Contains(kept, copy.Body);
        Assert.DoesNotContain(everything, copy.Body);
    }

    private static Task HandleAsync(
        OfficeAdminAlertTestKit kit,
        TenantPurgeNoticeDueIntegrationEvent evt,
        IRecipientResolver? resolver = null
    ) =>
        TenantPurgeNoticeDueConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            resolver ?? kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            kit.Correlation,
            NullLogger<TenantPurgeNoticeDueIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static TenantPurgeNoticeDueIntegrationEvent Notice(string stage) =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000a9"),
            TenantId = OfficeAdminAlertTestKit.Office,
            OfficeTenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = ClosedAt.AddMonths(11),
            CorrelationId = "corr-purge",
            Stage = stage,
            ClosedAtUtc = ClosedAt,
            ExportWindowEndsAtUtc = ClosedAt.AddDays(90),
            PurgeScheduledAtUtc = ClosedAt.AddMonths(12),
        };

    // La oficina perdió a su dueño; quedan los administradores.
    private sealed class AdminsOnly : IRecipientResolver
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
                    audience is ByPermission { PermissionCode: "settings.manage" }
                        ? [OfficeAdminAlertTestKit.Admin]
                        : []
                )
            );
    }

    private sealed class Nobody : IRecipientResolver
    {
        public Task<IReadOnlyList<Guid>> ResolveAsync(ByPermission audience, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<Result<IReadOnlyList<Guid>>> ResolveAsync(
            NotificationAudience audience,
            RecipientValidation validation,
            CancellationToken ct = default
        ) => Task.FromResult(Result.Success<IReadOnlyList<Guid>>([]));
    }
}
