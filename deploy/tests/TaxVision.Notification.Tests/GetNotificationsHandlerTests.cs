using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Notifications.Queries;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>F3-02 (CA-20): el log de envíos muestra destinatarios completos solo a administradores.</summary>
public sealed class GetNotificationsHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task An_employee_sees_masked_recipients()
    {
        var page = await HandleAsync(fullRecipients: false);

        Assert.Equal(["m***@example.com", "***1234"], page.Items.Select(i => i.Recipient));
        Assert.Equal("Your invoice", page.Items[0].Subject);
    }

    [Fact]
    public async Task An_administrator_sees_full_recipients()
    {
        var page = await HandleAsync(fullRecipients: true);

        Assert.Equal(["maria.lopez@example.com", "+18095551234"], page.Items.Select(i => i.Recipient));
    }

    [Theory]
    [InlineData("a@b.com", "a***@b.com")]
    [InlineData("12", "***")]
    [InlineData("", "***")]
    public void Masks_short_values_without_leaking_them(string recipient, string expected) =>
        Assert.Equal(expected, GetNotificationsHandler.MaskRecipient(recipient));

    private static async Task<BuildingBlocks.Common.PagedResult<NotificationResponse>> HandleAsync(bool fullRecipients)
    {
        var logs = new Logs([
            Log(NotificationChannel.Email, NotificationRecipient.ForEmail("maria.lopez@example.com").Value),
            Log(NotificationChannel.Sms, NotificationRecipient.ForPhone("+18095551234").Value),
        ]);

        var result = await GetNotificationsHandler.Handle(
            new GetNotificationsQuery(TenantId, FullRecipients: fullRecipients),
            logs,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private static NotificationLog Log(NotificationChannel channel, NotificationRecipient recipient) =>
        NotificationLog.Create(TenantId, channel, recipient, "Your invoice", "billing.invoice_sent", null, null).Value;

    private sealed class Logs(IReadOnlyList<NotificationLog> items) : INotificationLogRepository
    {
        public Task AddAsync(NotificationLog log, CancellationToken ct = default) => Task.CompletedTask;

        public Task<(IReadOnlyList<NotificationLog> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            NotificationStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult((items, items.Count));

        public Task<NotificationLog?> GetByRelatedEventIdAsync(
            Guid tenantId,
            Guid relatedEventId,
            string templateKey,
            string recipient,
            CancellationToken ct = default
        ) => Task.FromResult<NotificationLog?>(null);

        public Task<NotificationLog?> GetByRelatedEventAsync(
            Guid tenantId,
            Guid relatedEventId,
            string kind,
            NotificationChannel channel,
            string recipient,
            CancellationToken ct = default
        ) => Task.FromResult<NotificationLog?>(null);
    }
}
