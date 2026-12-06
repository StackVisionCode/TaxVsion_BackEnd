using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Application.Platform;
using TaxVision.Postmaster.Domain.Suppression;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Persistence.Repositories;
using TaxVision.Postmaster.Tests.Consumers;
using TaxVision.Postmaster.Tests.TestDoubles;

namespace TaxVision.Postmaster.Tests.Operations;

/// <summary>
/// V2-F8-L06, decisión del dueño: el operador quita una supresión por rebote con motivo y queda auditado; una queja de
/// spam nunca se levanta. La supresión se elige por su id (la lista va enmascarada).
/// </summary>
public sealed class LiftBounceSuppressionTests
{
    private const string Reason = "Client fixed the mailbox and called support (ticket 4512).";

    [Fact]
    public async Task Lifts_a_hard_bounce_and_records_the_operator()
    {
        await using var db = OperationsTestData.NewDb();
        var tenantId = Guid.NewGuid();
        var entry = await OperationsTestData.SuppressedAsync(
            db,
            tenantId,
            "jane.doe@client-mail.com",
            SuppressionReason.HardBounce
        );
        var bus = new FakeMessageBus();

        var result = await HandleAsync(db, bus, Command(tenantId, entry.Id));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, await db.SuppressionListEntries.CountAsync());
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PostmasterOperatorAudit.BounceSuppressionLifted, record.Action);
        Assert.Equal(PostmasterOperatorAudit.SuppressionResource, record.ResourceType);
        Assert.Equal("j***@client-mail.com", record.ResourceId);
        Assert.Equal(tenantId, record.TargetTenantId);
        Assert.Equal(Reason, record.Reason);
        Assert.DoesNotContain("jane.doe", record.BeforeJson ?? "");
    }

    [Fact]
    public async Task Never_lifts_a_spam_complaint()
    {
        await using var db = OperationsTestData.NewDb();
        var tenantId = Guid.NewGuid();
        var entry = await OperationsTestData.SuppressedAsync(
            db,
            tenantId,
            "angry@client-mail.com",
            SuppressionReason.Complaint
        );
        var bus = new FakeMessageBus();

        var result = await HandleAsync(db, bus, Command(tenantId, entry.Id));

        Assert.True(result.IsFailure);
        Assert.Equal("SuppressionListEntry.ComplaintNeverLifted", result.Error.Code);
        Assert.Equal(1, await db.SuppressionListEntries.CountAsync());
        OperatorStamps.NoAudit(bus.Published);
    }

    [Theory]
    [InlineData(SuppressionReason.Manual)]
    [InlineData(SuppressionReason.AbuseReport)]
    public async Task Only_bounces_are_lifted_by_the_operator(SuppressionReason reason)
    {
        await using var db = OperationsTestData.NewDb();
        var tenantId = Guid.NewGuid();
        var entry = await OperationsTestData.SuppressedAsync(db, tenantId, "kept@client-mail.com", reason);

        var result = await HandleAsync(db, new FakeMessageBus(), Command(tenantId, entry.Id));

        Assert.True(result.IsFailure);
        Assert.Equal("SuppressionListEntry.NotABounce", result.Error.Code);
        Assert.Equal(1, await db.SuppressionListEntries.CountAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    public async Task Requires_a_reason(string? reason)
    {
        await using var db = OperationsTestData.NewDb();
        var tenantId = Guid.NewGuid();
        var entry = await OperationsTestData.SuppressedAsync(
            db,
            tenantId,
            "jane@client-mail.com",
            SuppressionReason.HardBounce
        );

        var result = await HandleAsync(db, new FakeMessageBus(), Command(tenantId, entry.Id) with { Reason = reason });

        Assert.True(result.IsFailure);
        Assert.Equal(1, await db.SuppressionListEntries.CountAsync());
    }

    [Fact]
    public async Task Another_office_is_not_touched()
    {
        await using var db = OperationsTestData.NewDb();
        var entry = await OperationsTestData.SuppressedAsync(
            db,
            Guid.NewGuid(),
            "jane@client-mail.com",
            SuppressionReason.HardBounce
        );

        var result = await HandleAsync(db, new FakeMessageBus(), Command(Guid.NewGuid(), entry.Id));

        Assert.True(result.IsFailure);
        Assert.Equal("SuppressionListEntry.NotFound", result.Error.Code);
        Assert.Equal(1, await db.SuppressionListEntries.CountAsync());
    }

    [Fact]
    public async Task Unknown_id_is_not_found()
    {
        await using var db = OperationsTestData.NewDb();

        var result = await HandleAsync(db, new FakeMessageBus(), Command(Guid.NewGuid(), Guid.NewGuid()));

        Assert.True(result.IsFailure);
        Assert.Equal("SuppressionListEntry.NotFound", result.Error.Code);
    }

    [Fact]
    public void A_complaint_entry_refuses_the_operator_lift()
    {
        var entry = SuppressionListEntry
            .Create(Guid.NewGuid(), "x@client-mail.com", SuppressionReason.Complaint, null, null, DateTime.UtcNow)
            .Value;

        Assert.True(entry.EnsureOperatorCanLift().IsFailure);
    }

    private static LiftBounceSuppressionCommand Command(Guid tenantId, Guid suppressionId) =>
        new(tenantId, suppressionId, Reason, OperatorStamps.Operator);

    private static Task<Result> HandleAsync(
        PostmasterDbContext db,
        FakeMessageBus bus,
        LiftBounceSuppressionCommand command
    ) =>
        LiftBounceSuppressionHandler.Handle(
            command,
            new SuppressionListRepository(db),
            db,
            bus,
            CancellationToken.None
        );
}
