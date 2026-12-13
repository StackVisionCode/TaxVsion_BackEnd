using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Purge;
using TaxVision.Postmaster.Domain.Feedback;
using TaxVision.Postmaster.Domain.Idempotency;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.ValueObjects;
using TaxVision.Postmaster.Infrastructure.Purge;

namespace TaxVision.Postmaster.Tests.Integration;

/// <summary>
/// D-82 (PB-07) contra SQL real: al borrar un cliente, sus envíos quedan sin dirección, nombre ni asunto; con un
/// correo compartido solo cambia el destinatario; lo demás de la oficina no se toca.
/// </summary>
[Collection(PostmasterTemporaryDatabase.Collection)]
public sealed class PostmasterCustomerErasureConsumerTests : IAsyncLifetime
{
    private const string AnaPayload = "{\"email\":\"ana@example.test\",\"event\":\"delivered\"}";

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();
    private readonly PostmasterTemporaryDatabase _database = new("pmserase");

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task The_client_sends_lose_address_name_subject_and_payload_but_keep_the_technical_record()
    {
        var sentAt = DateTime.UtcNow.AddDays(-3);
        var own = await SeedAsync(
            _tenant,
            "Your 2025 return",
            sentAt,
            ("ana@example.test", "Ana Lopez"),
            ("team@office.test", "Team")
        );
        var other = await SeedAsync(_tenant, "Welcome Bob", sentAt, ("bob@example.test", "Bob"));
        var otherOffice = await SeedAsync(_otherTenant, "Other office", sentAt, ("ana@example.test", "Ana Lopez"));
        await using (var seed = _database.NewContext())
            await seed
                .SentMessages.IgnoreQueryFilters()
                .Where(m => m.Id == own.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.ErrorReason, "550 5.1.1 <ANA@example.test>: no mailbox"));

        var ack = await EraseAsync([" ANA@Example.test "], []);

        Assert.NotNull(ack);
        Assert.Equal("Postmaster", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        Assert.Equal(2, ack.AnonymizedRecords);
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Equal([PostmasterCustomerErasureParticipant.DeliveryHistory], ack.Retained);

        await using var db = _database.NewContext();
        var message = await LoadAsync(db, own.Id);
        Assert.Equal(PostmasterCustomerErasureParticipant.ErasedSubject, message.Subject);
        Assert.Equal(SentMessageStatus.Sent, message.Status);
        Assert.Equal("system-smtp", message.ProviderCode);
        Assert.NotNull(message.SentAtUtc);
        Assert.Equal("550 5.1.1 <erased@erased.invalid>: no mailbox", message.ErrorReason);
        var ana = Assert.Single(message.Recipients, r => r.Type == RecipientType.To);
        Assert.Equal(PostmasterCustomerErasureParticipant.ErasedAddress, ana.Address);
        Assert.Null(ana.DisplayName);
        Assert.Equal(DeliveryOutcome.Delivered, ana.Outcome);
        Assert.Equal(1, ana.OpenCount);
        var team = Assert.Single(message.Recipients, r => r.Type == RecipientType.Cc);
        Assert.Equal("team@office.test", team.Address);
        Assert.Equal("Team", team.DisplayName);
        Assert.All(message.Events, e => Assert.Null(e.RawPayload));
        Assert.NotEmpty(message.Events);

        await AssertUntouchedAsync(db, other.Id, "Welcome Bob", "bob@example.test");
        await AssertUntouchedAsync(db, otherOffice.Id, "Other office", "ana@example.test");
    }

    [Fact(Timeout = 120_000)]
    public async Task A_shared_email_only_loses_the_matching_recipient()
    {
        var sentAt = DateTime.UtcNow.AddDays(-3);
        var household = await SeedAsync(
            _tenant,
            "Household letter",
            sentAt,
            ("home@example.test", "Ana and Sam"),
            ("sam@example.test", "Sam")
        );

        var ack = await EraseAsync([], ["Home@Example.test"]);

        Assert.NotNull(ack);
        Assert.Equal(1, ack.AnonymizedRecords);
        await using var db = _database.NewContext();
        var message = await LoadAsync(db, household.Id);
        Assert.Equal("Household letter", message.Subject);
        var home = Assert.Single(
            message.Recipients,
            r => r.Address == PostmasterCustomerErasureParticipant.ErasedAddress
        );
        Assert.Null(home.DisplayName);
        Assert.Null(
            Assert
                .Single(message.Events, e => e.RecipientId == home.Id && e.EventType == SentMessageEventType.Delivered)
                .RawPayload
        );
        var sam = Assert.Single(message.Recipients, r => r.Address == "sam@example.test");
        Assert.Equal("Sam", sam.DisplayName);
        Assert.Equal(
            AnaPayload,
            Assert
                .Single(message.Events, e => e.RecipientId == sam.Id && e.EventType == SentMessageEventType.Delivered)
                .RawPayload
        );
    }

    /// <summary>F63: la dirección también viajaba dentro de la clave del envío y de los avisos sin dueño.</summary>
    [Fact(Timeout = 120_000)]
    public async Task The_address_is_also_removed_from_the_send_keys_and_the_unmatched_notices()
    {
        var sentAt = DateTime.UtcNow.AddDays(-3);
        var own = await SeedAsync(_tenant, "Your 2025 return", sentAt, ("ana@example.test", "Ana Lopez"));
        var shared = await SeedAsync(_tenant, "Household letter", sentAt, ("home@example.test", "Ana and Sam"));
        var other = await SeedAsync(_tenant, "Welcome Joana", sentAt, ("joana@example.test", "Joana"));
        var otherOffice = await SeedAsync(_otherTenant, "Other office", sentAt, ("ana@example.test", "Ana Lopez"));
        await SetKeyAsync(own, "invite:ana@example.test:1");
        await SetKeyAsync(shared, "invite:HOME@example.test:1");
        await SetKeyAsync(other, "invite:joana@example.test:1");
        await SetKeyAsync(otherOffice, "invite:ana@example.test:1");
        await using (var seed = _database.NewContext())
        {
            seed.EmailIdempotencies.Add(
                EmailIdempotency
                    .Reserve(_tenant, "invite:joana@example.test:2", DateTime.UtcNow, TimeSpan.FromDays(7))
                    .Value
            );
            seed.UnmatchedDeliveryFeedback.AddRange(
                Notice("n-1", AnaPayload),
                Notice("n-2", "{\"email\":\"bob@x.test\"}")
            );
            await seed.SaveChangesAsync();
        }

        await EraseAsync(["ana@example.test"], ["home@example.test"]);

        await using var db = _database.NewContext();
        Assert.Equal($"erased:{own.Id}", (await LoadAsync(db, own.Id)).IdempotencyKey, ignoreCase: true);
        Assert.Equal($"erased:{shared.Id}", (await LoadAsync(db, shared.Id)).IdempotencyKey, ignoreCase: true);
        Assert.Equal("invite:joana@example.test:1", (await LoadAsync(db, other.Id)).IdempotencyKey);
        Assert.Equal("invite:ana@example.test:1", (await LoadAsync(db, otherOffice.Id)).IdempotencyKey);
        var reservations = await db.EmailIdempotencies.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.Equal(
            new[] { other.Id, otherOffice.Id }.Order(),
            reservations.Where(r => r.SentMessageId != null).Select(r => r.SentMessageId!.Value).Order()
        );
        Assert.Single(reservations, r => r.IdempotencyKey == "invite:joana@example.test:2");
        var notices = await db.UnmatchedDeliveryFeedback.AsNoTracking().ToDictionaryAsync(n => n.SourceEventId);
        Assert.Null(notices["n-1"].RawPayload);
        Assert.NotNull(notices["n-2"].RawPayload);
    }

    private static UnmatchedDeliveryFeedback Notice(string id, string payload) =>
        UnmatchedDeliveryFeedback.Create("smtp2go", id, null, null, payload, DateTime.UtcNow);

    private async Task SetKeyAsync(SentMessage message, string key)
    {
        await using var db = _database.NewContext();
        await db
            .SentMessages.IgnoreQueryFilters()
            .Where(m => m.Id == message.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.IdempotencyKey, key));
        var reservation = EmailIdempotency.Reserve(message.TenantId, key, DateTime.UtcNow, TimeSpan.FromDays(7)).Value;
        reservation.Complete(message.Id, DateTime.UtcNow);
        db.EmailIdempotencies.Add(reservation);
        await db.SaveChangesAsync();
    }

    [Fact(Timeout = 120_000)]
    public async Task A_second_request_is_harmless_and_one_without_emails_changes_nothing()
    {
        var sentAt = DateTime.UtcNow.AddDays(-3);
        var own = await SeedAsync(_tenant, "Your 2025 return", sentAt, ("ana@example.test", "Ana Lopez"));
        await EraseAsync(["ana@example.test"], []);

        var retry = await EraseAsync(["ana@example.test"], [], attempt: 2);
        var without = await EraseAsync(null, null, attempt: 3);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.AnonymizedRecords);
        Assert.NotNull(without);
        Assert.Equal(0, without.AnonymizedRecords);
        Assert.Equal([PostmasterCustomerErasureConsumer.EmailsNotProvided], without.Retained);
        await using var db = _database.NewContext();
        Assert.Equal(PostmasterCustomerErasureParticipant.ErasedSubject, (await LoadAsync(db, own.Id)).Subject);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(
        IReadOnlyList<string>? own,
        IReadOnlyList<string>? shared,
        int attempt = 1
    )
    {
        await using var db = _database.NewContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await PostmasterCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = _tenant,
                CustomerId = _customerId,
                ErasureId = _erasureId,
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
                CustomerEmails = own,
                SharedCustomerEmails = shared,
            },
            new PostmasterCustomerErasureParticipant(db),
            db,
            TimeProvider.System,
            NullLogger<IPostmasterCustomerErasure>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    /// <summary>Correo enviado y entregado; cada destinatario con su aviso del proveedor (payload crudo) y una apertura.</summary>
    private async Task<SentMessage> SeedAsync(
        Guid tenantId,
        string subject,
        DateTime sentAtUtc,
        params (string Address, string Name)[] recipients
    )
    {
        var message = SentMessage
            .Queue(
                tenantId,
                Guid.NewGuid().ToString("N"),
                subject,
                "no-reply@office.test",
                EmailStream.Transactional,
                "system-smtp",
                null,
                null,
                null,
                null,
                null,
                sentAtUtc
            )
            .Value;
        for (var i = 0; i < recipients.Length; i++)
            message.AddRecipient(
                recipients[i].Address,
                i == 0 ? RecipientType.To : RecipientType.Cc,
                recipients[i].Name
            );
        message.MarkAsSending();
        message.MarkAsSent($"provider-{message.Id:N}", sentAtUtc);
        foreach (var recipient in message.Recipients.ToList())
        {
            var delivered = DeliveryFeedback
                .ForOutcome(
                    DeliveryOutcome.Delivered,
                    sentAtUtc.AddMinutes(1),
                    FeedbackSource.Smtp2Go,
                    Guid.NewGuid().ToString("N"),
                    null
                )
                .Value;
            Assert.True(message.ApplyDeliveryFeedback(recipient.Id, delivered, AnaPayload).IsSuccess);
            var opened = DeliveryFeedback
                .ForSignal(
                    EngagementSignal.Opened,
                    sentAtUtc.AddMinutes(2),
                    FeedbackSource.Smtp2Go,
                    Guid.NewGuid().ToString("N")
                )
                .Value;
            Assert.True(message.ApplyDeliveryFeedback(recipient.Id, opened, AnaPayload).IsSuccess);
        }

        await using var db = _database.NewContext();
        db.SentMessages.Add(message);
        await db.SaveChangesAsync();
        return message;
    }

    private static Task<SentMessage> LoadAsync(Infrastructure.Persistence.PostmasterDbContext db, Guid id) =>
        db
            .SentMessages.IgnoreQueryFilters()
            .AsNoTracking()
            .Include(m => m.Recipients)
            .Include(m => m.Events)
            .SingleAsync(m => m.Id == id);

    private static async Task AssertUntouchedAsync(
        Infrastructure.Persistence.PostmasterDbContext db,
        Guid id,
        string subject,
        string address
    )
    {
        var message = await LoadAsync(db, id);
        Assert.Equal(subject, message.Subject);
        Assert.Equal(address, Assert.Single(message.Recipients).Address);
        Assert.Contains(message.Events, e => e.RawPayload == AnaPayload);
    }
}
