extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentClient.Application.Abstractions.Payments;
using TaxVision.PaymentClient.Application.Purge;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Providers;
using TaxVision.PaymentClient.Infrastructure.Purge;
using TaxVision.PaymentClient.Tests.Application;

namespace TaxVision.PaymentClient.Tests.Integration;

/// <summary>
/// V2-F5-L11 contra SQL real: la purga borra solo la oficina pedida (incluidos sus métodos de pago tokenizados, solo
/// en local) y un reintento no hace daño. Base propia: las filas de relleno no las ve ninguna otra prueba.
/// </summary>
public sealed class PaymentClientTenantPurgeConsumerTests : IAsyncLifetime
{
    // Proyección de la oficina: su clave es el id de la oficina, no lleva TenantId.
    private static readonly string[] PurgedWithoutTenantId = ["Tenants"];

    // Auditoría de la oficina: se conserva (decisión del dueño).
    private static readonly string[] Retained = ["PaymentAuditEntries"];

    private static readonly TemporaryTestDatabase Database = new(
        "payc_purge",
        () =>
            Environment.GetEnvironmentVariable("PAYMENTCLIENT_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("7c2a4f19-3e6b-4d02-8a91-paymentclient1")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException(
                "Set PAYMENTCLIENT_DB_CONNECTION or the Api user-secrets to run this test."
            ),
        connection =>
        {
            using var db = NewContext(connection);
            db.Database.EnsureCreated();
        }
    );

    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _runId = Guid.NewGuid();
    private readonly WebhookAutoSetupTests.RegisteringProvider _stripe = new();
    private readonly IPaymentAdapterFactory _adapters;
    private TenantRowSeeder _seeder = null!;

    public PaymentClientTenantPurgeConsumerTests()
    {
        var services = new ServiceCollection().AddKeyedSingleton<IPaymentProvider>(PaymentProviderCode.Stripe, _stripe);
        _adapters = new KeyedPaymentAdapterFactory(services.BuildServiceProvider(), [PaymentProviderCode.Stripe]);
    }

    public async Task InitializeAsync()
    {
        _seeder = new TenantRowSeeder(
            Database.ConnectionString,
            isTenantColumn: (table, column) => column == "TenantId" || (table == "Tenants" && column == "Id")
        );
        await _seeder.SeedAsync([_target, _other]);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(Timeout = 120_000)]
    public async Task Deletes_only_the_target_tenant()
    {
        var expected = ExpectedPurgedTables();

        var ack = await PurgeAsync(_target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("PaymentClient", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_runId, ack.PurgeRunId);
        Assert.Equal(expected.Count, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal([TenantPurgeLegalExceptions.OfficeAuditRecords], ack.RetainedLegalExceptions);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        var expected = ExpectedPurgedTables();
        await PurgeAsync(_target, attempt: 1);

        var retry = await PurgeAsync(_target, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(_runId, retry.PurgeRunId);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_is_never_purged()
    {
        var ack = await PurgeAsync(PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var table in _seeder.Tables)
            Assert.True(await _seeder.ExistsAsync(table, _target), table);
    }

    // CP-06: el webhook que TaxOffix registró en la cuenta del proveedor se quita antes de borrar sus claves.
    [Theory(Timeout = 120_000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removes_the_webhooks_of_the_office_at_the_provider(bool providerAnswers)
    {
        await SetWebhookAsync(_target, "we_target");
        await SetWebhookAsync(_other, "we_other");
        if (!providerAnswers)
            _stripe.DeleteResult = Result.Failure(new Error("Stripe.Webhook.DeleteFailed", "Key revoked."));

        var ack = await PurgeAsync(_target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal(["we_target"], _stripe.Deleted);
        Assert.False(await _seeder.ExistsAsync("TenantPaymentConfigs", _target));
    }

    private static async Task SetWebhookAsync(Guid tenant, string webhookId)
    {
        await using var db = NewContext(Database.ConnectionString);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE dbo.TenantPaymentConfigs SET ProviderCode = N'Stripe', Mode = N'DirectApiKeys',
                SecretKeyEncrypted = N'enc:sk_test', ProviderWebhookId = {webhookId} WHERE TenantId = {tenant}
            """
        );
    }

    private static PaymentClientDbContext NewContext(string connection) =>
        new(new DbContextOptionsBuilder<PaymentClientDbContext>().UseSqlServer(connection).Options, new NoTenant());

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid tenant, int attempt)
    {
        await using var db = NewContext(Database.ConnectionString);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await PaymentClientTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenant,
                PurgedTenantId = tenant,
                PurgeRunId = _runId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-91),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new PaymentClientTenantPurgeParticipant(
                db,
                _adapters,
                new PrefixSecretProtector(),
                NullLogger<PaymentClientTenantPurgeParticipant>.Instance
            ),
            db,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    private static HashSet<string> ExpectedPurgedTables()
    {
        using var db = NewContext(Database.ConnectionString);
        return db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null)
            .Select(e => e.GetTableName()!)
            .Except(Retained)
            .Concat(PurgedWithoutTenantId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task AssertOnlyTargetPurgedAsync(HashSet<string> purged)
    {
        foreach (var table in _seeder.Tables)
        {
            Assert.True(await _seeder.ExistsAsync(table, _other), $"{table}: the other office lost its row.");
            Assert.Equal(!purged.Contains(table), await _seeder.ExistsAsync(table, _target));
        }
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
