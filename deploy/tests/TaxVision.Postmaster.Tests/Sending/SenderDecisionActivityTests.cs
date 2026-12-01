using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Application.Sending.Queries.GetSentMessageDetail;
using TaxVision.Postmaster.Application.Sending.Queries.ListSentMessages;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Persistence.Repositories;

namespace TaxVision.Postmaster.Tests.Sending;

/// <summary>
/// «Email activity» devuelve la política y el motivo de cada envío nuevo y nulos en los antiguos, y filtra por motivo
/// (<c>?reason=</c>), con <c>on_behalf</c> para «Sent on your behalf».
/// </summary>
public sealed class SenderDecisionActivityTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task New_messages_carry_policy_and_reason_and_old_ones_null()
    {
        await using var db = CreateContext();
        await AddAsync(db, SenderPolicy.SystemBranded, SenderDecisionReason.SystemBranded);
        await AddAsync(db, policy: null, reason: null);

        var page = await ListAsync(db, reason: null);

        Assert.Contains(page.Items, i => i.SenderPolicy == "SystemBranded" && i.DecisionReason == "system_branded");
        Assert.Contains(page.Items, i => i.SenderPolicy is null && i.DecisionReason is null);
    }

    [Fact]
    public async Task The_detail_carries_policy_and_reason()
    {
        await using var db = CreateContext();
        var message = await AddAsync(db, SenderPolicy.OfficePreferred, SenderDecisionReason.NoMailbox);

        var detail = await GetSentMessageDetailHandler.Handle(
            new GetSentMessageDetailQuery(TenantId, message.Id, MaskRecipients: false),
            new SentMessageRepository(db),
            CancellationToken.None
        );

        Assert.Equal("OfficePreferred", detail.Value.SenderPolicy);
        Assert.Equal("no_mailbox", detail.Value.DecisionReason);
    }

    [Fact]
    public async Task The_reason_filter_narrows_the_list()
    {
        await using var db = CreateContext();
        await AddAsync(db, SenderPolicy.OfficePreferred, SenderDecisionReason.NoMailbox);
        await AddAsync(db, SenderPolicy.OfficePreferred, SenderDecisionReason.OfficeMailbox);
        await AddAsync(db, SenderPolicy.SystemOnly, SenderDecisionReason.SystemOnly);

        var noMailbox = await ListAsync(db, "no_mailbox");
        var onBehalf = await ListAsync(db, "on_behalf");

        Assert.Equal("no_mailbox", Assert.Single(noMailbox.Items).DecisionReason);
        Assert.Equal("no_mailbox", Assert.Single(onBehalf.Items).DecisionReason);
    }

    [Fact]
    public void An_unknown_reason_is_a_bad_request()
    {
        var filter = SentMessageActivityFilter.Create(null, null, null, null, reason: "because");

        Assert.True(filter.IsFailure);
        Assert.Equal("SentMessageActivityFilter.InvalidReason", filter.Error.Code);
    }

    private static async Task<BuildingBlocks.Common.PagedResult<SentMessageSummaryDto>> ListAsync(
        PostmasterDbContext db,
        string? reason
    ) =>
        await ListSentMessagesHandler.Handle(
            new ListSentMessagesQuery(
                TenantId,
                SentMessageActivityFilter.Create(null, null, null, null, reason: reason).Value,
                1,
                25,
                MaskRecipients: false
            ),
            new SentMessageRepository(db),
            CancellationToken.None
        );

    private static async Task<SentMessage> AddAsync(PostmasterDbContext db, SenderPolicy? policy, string? reason)
    {
        var message = SentMessage
            .Queue(
                TenantId,
                Guid.NewGuid().ToString("N"),
                "Hello",
                "no-reply@taxoffix.com",
                EmailStream.Transactional,
                "system-smtp",
                null,
                null,
                null,
                null,
                null,
                DateTime.UtcNow
            )
            .Value;
        message.AddRecipient("client@example.com", RecipientType.To, null);
        if (policy is { } p && reason is not null)
            message.RecordSenderDecision(p, reason);
        await db.SentMessages.AddAsync(message);
        await db.SaveChangesAsync();
        return message;
    }

    private static PostmasterDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<PostmasterDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenantContext()
        );

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
