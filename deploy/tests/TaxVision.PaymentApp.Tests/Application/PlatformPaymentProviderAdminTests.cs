using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Application.PlatformProviders;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

public sealed class PlatformPaymentProviderAdminTests
{
    private const string SecretKey = "sk_test_51AbCdEf1234";
    private const string WebhookSecret = "whsec_abc123XYZ";
    private const string Reason = "Quarterly credential rotation";

    private readonly Repository _providers = new();
    private readonly Cipher _cipher = new();
    private readonly Tester _tester = new();
    private readonly AuditWriter _audit = new();
    private readonly UnitOfWork _unitOfWork = new();
    private readonly CapturingMessageBus _bus = new();

    private static Dictionary<string, string?> Stripe(string secretKey = SecretKey) =>
        new()
        {
            [PlatformProviderFields.SecretKey] = secretKey,
            [PlatformProviderFields.WebhookSecret] = WebhookSecret,
        };

    private Task<BuildingBlocks.Results.Result<PlatformPaymentProviderAdminResponse>> ConfigureAsync(
        Dictionary<string, string?> values,
        bool confirmLive = false,
        string? reason = Reason
    ) =>
        ConfigurePlatformPaymentProviderHandler.Handle(
            new ConfigurePlatformPaymentProviderCommand(
                PaymentProviderCode.Stripe,
                values,
                confirmLive,
                reason,
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            _providers,
            _cipher,
            _tester,
            _audit,
            _unitOfWork,
            _bus,
            new Correlation(),
            TimeProvider.System,
            CancellationToken.None
        );

    [Fact]
    public async Task Saving_stores_ciphertext_and_neither_audit_nor_response_carry_a_secret()
    {
        var result = await ConfigureAsync(Stripe());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(1, _unitOfWork.Saves);
        var local = Assert.Single(_audit.Entries);
        Assert.Equal(PaymentAuditAction.PlatformProviderConfigured, local.Action);
        var operatorAudit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.PlatformProviderConfigured, operatorAudit.Action);
        Assert.Equal(Reason, operatorAudit.Reason);

        var visible =
            JsonSerializer.Serialize(result.Value)
            + JsonSerializer.Serialize(local)
            + JsonSerializer.Serialize(operatorAudit)
            + JsonSerializer.Serialize(_providers.Items.Single().Fields);
        Assert.DoesNotContain(SecretKey, visible);
        Assert.DoesNotContain(WebhookSecret, visible);
        Assert.Contains("1234", visible);
    }

    [Theory]
    [InlineData(PlatformProviderConnectionOutcome.Rejected, "PlatformProvider.CredentialsRejected")]
    [InlineData(PlatformProviderConnectionOutcome.Unreachable, "PlatformProvider.Unreachable")]
    public async Task Credentials_the_provider_does_not_accept_never_replace_the_ones_in_use(
        PlatformProviderConnectionOutcome outcome,
        string error
    )
    {
        await ConfigureAsync(Stripe());
        var provider = _providers.Items.Single();
        var before = provider.Field(PlatformProviderFields.SecretKey)!.Value;
        _tester.Outcome = outcome;

        var result = await ConfigureAsync(Stripe("sk_test_51Broken9999"));

        Assert.Equal(error, result.Error.Code);
        // El agregado queda intacto: con AutoApplyTransactions un cambio en memoria se guardaría.
        Assert.Equal(before, provider.Field(PlatformProviderFields.SecretKey)!.Value);
        Assert.Equal(1, provider.CredentialsVersion);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task The_check_runs_with_the_stored_values_plus_the_new_ones()
    {
        await ConfigureAsync(Stripe());

        await ConfigureAsync(new() { [PlatformProviderFields.WebhookSecret] = "whsec_rotated77" });

        Assert.Equal(SecretKey, _tester.Last![PlatformProviderFields.SecretKey]);
        Assert.Equal("whsec_rotated77", _tester.Last[PlatformProviderFields.WebhookSecret]);
    }

    [Fact]
    public async Task Live_keys_without_confirmation_are_refused_before_calling_the_provider()
    {
        var result = await ConfigureAsync(Stripe("sk_live_51AbCdEf1234"));

        Assert.Equal(PlatformProviderErrors.LiveNotConfirmed, result.Error);
        Assert.Null(_tester.Last);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task A_missing_reason_or_encryption_key_saves_nothing()
    {
        Assert.Equal("Platform.ReasonInvalid", (await ConfigureAsync(Stripe(), reason: "short")).Error.Code);

        _cipher.IsAvailable = false;
        Assert.Equal("PlatformProvider.EncryptionKeyMissing", (await ConfigureAsync(Stripe())).Error.Code);
        Assert.Empty(_providers.Items);
    }

    [Fact]
    public async Task The_list_shows_every_provider_even_when_nothing_is_stored()
    {
        var result = await ListPlatformPaymentProvidersHandler.Handle(
            new ListPlatformPaymentProvidersQuery(),
            _providers,
            _cipher,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Equal(["Stripe", "PayPal", "Intellipay"], result.Value.Select(provider => provider.Code));
        Assert.All(result.Value, provider => Assert.False(provider.Configured));
    }

    private sealed class Repository : IPlatformPaymentProviderRepository
    {
        public List<PlatformPaymentProvider> Items { get; } = [];

        public Task<IReadOnlyList<PlatformPaymentProvider>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlatformPaymentProvider>>(Items);

        public Task<PlatformPaymentProvider?> GetAsync(PaymentProviderCode code, CancellationToken ct = default) =>
            Task.FromResult(Items.FirstOrDefault(provider => provider.Code == code));

        public Task AddAsync(PlatformPaymentProvider provider, CancellationToken ct = default)
        {
            Items.Add(provider);
            return Task.CompletedTask;
        }
    }

    private sealed class Cipher : IPlatformProviderSecretCipher
    {
        public bool IsAvailable { get; set; } = true;

        public string Protect(string plaintext) => Convert.ToBase64String(plaintext.Select(c => (byte)c).ToArray());

        public bool TryUnprotect(string stored, out string plaintext)
        {
            plaintext = new string(Convert.FromBase64String(stored).Select(b => (char)b).ToArray());
            return true;
        }
    }

    private sealed class Tester : IPlatformProviderConnectionTester
    {
        public PlatformProviderConnectionOutcome Outcome { get; set; } = PlatformProviderConnectionOutcome.Succeeded;
        public IReadOnlyDictionary<string, string>? Last { get; private set; }

        public Task<PlatformProviderConnectionCheck> TestAsync(
            PaymentProviderCode code,
            IReadOnlyDictionary<string, string>? candidate,
            CancellationToken ct
        )
        {
            Last = candidate;
            return Task.FromResult(new PlatformProviderConnectionCheck(Outcome));
        }
    }

    private sealed class AuditWriter : IPaymentAuditLogWriter
    {
        public List<PaymentAuditEntry> Entries { get; } = [];

        public Task AppendAsync(PaymentAuditEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class UnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }

    private sealed class Correlation : ICorrelationContext
    {
        public string CorrelationId => "test-correlation";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new MemoryStream();
    }
}
