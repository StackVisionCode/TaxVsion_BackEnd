using System.Security.Cryptography;
using System.Text.Json;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Push.Apple;
using TaxVision.Notification.Domain.Pushing;
using TaxVision.Notification.Tests.EmailAccounts;

namespace TaxVision.Notification.Tests.ApplePush;

/// <summary>La consola guarda la clave de Apple cifrada, probada con Apple y sin mostrarla nunca.</summary>
public sealed class AppleCallPushAdminTests
{
    private const string Reason = "First setup of the key";
    private static readonly PlatformOperatorStamp Stamp = new(Guid.NewGuid(), "203.0.113.7", "trace-ops");
    private static readonly string Pem = NewKey(ECCurve.NamedCurves.nistP256);
    private static readonly AppleCallPushInput Valid = new(
        true,
        "KEY1234567",
        "TEAM123456",
        "com.taxoffix.mileage",
        false,
        Pem
    );

    private readonly Accounts _accounts = new();
    private readonly Tester _tester = new();
    private readonly FakeSecretProtector _protector = new();
    private readonly FakeAccountsUnitOfWork _unitOfWork = new();
    private readonly FakeAccountsPublisher _publisher = new();

    private Task<Result<AppleCallPushResponse>> SaveAsync(AppleCallPushInput input, string? reason = Reason) =>
        ConfigureAppleCallPushHandler.Handle(
            new(input, reason, Stamp.OperatorUserId, Stamp),
            _accounts,
            _protector,
            _tester,
            Options.Create(new AppleCallPushDefaults()),
            _unitOfWork,
            _publisher,
            TimeProvider.System,
            default
        );

    [Fact]
    public async Task The_key_never_appears_in_the_row_the_answer_the_audit_or_the_log()
    {
        var result = await SaveAsync(Valid with { KeyId = " KEY1234567 " });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal("KEY1234567", result.Value.KeyId);
        var audit = Assert.Single(_publisher.Published);
        var visible =
            JsonSerializer.Serialize(result.Value)
            + JsonSerializer.Serialize(audit, audit.GetType())
            + JsonSerializer.Serialize(_accounts.Item)
            + new ConfigureAppleCallPushCommand(Valid, Reason, Guid.NewGuid())
            + _tester.Last;
        Assert.DoesNotContain(Pem.Split('\n')[1].Trim(), visible);
        Assert.Contains("notification.apple_push_configured", visible);
    }

    [Theory]
    [InlineData(AppleCallPushOutcome.Rejected, "ApplePush.Rejected")]
    [InlineData(AppleCallPushOutcome.Unreachable, "ApplePush.Unreachable")]
    public async Task A_key_that_fails_the_test_never_replaces_the_one_in_use(
        AppleCallPushOutcome outcome,
        string error
    )
    {
        await SaveAsync(Valid);
        _tester.Outcome = outcome;

        var result = await SaveAsync(
            Valid with
            {
                KeyId = "KEY7654321",
                PrivateKey = NewKey(ECCurve.NamedCurves.nistP256),
            }
        );

        Assert.Equal(error, result.Error.Code);
        // Con AutoApplyTransactions un cambio en memoria se guardaría.
        Assert.Equal(("KEY1234567", 1L), (_accounts.Item!.KeyId, _accounts.Item.Version));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task Turning_it_off_works_even_if_apple_is_down_and_turning_it_on_is_checked()
    {
        await SaveAsync(Valid);
        _tester.Outcome = AppleCallPushOutcome.Unreachable;

        Assert.True((await SaveAsync(Valid with { Enabled = false, PrivateKey = null })).IsSuccess);
        Assert.Equal("ApplePush.Unreachable", (await SaveAsync(Valid with { PrivateKey = null })).Error.Code);
        Assert.False(_accounts.Item!.Enabled);
    }

    [Fact]
    public async Task An_empty_key_keeps_the_saved_one_and_no_change_saves_nothing()
    {
        await SaveAsync(Valid);
        await SaveAsync(Valid with { PrivateKey = null });
        Assert.Equal(1, _unitOfWork.Saves);

        await SaveAsync(Valid with { PrivateKey = null, UseSandbox = true });
        Assert.Equal(Pem.Trim(), _tester.Last!.PrivateKey);
        Assert.Equal(2, _unitOfWork.Saves);

        _protector.WrongKey = true;
        Assert.Equal("ApplePush.KeyRequired", (await SaveAsync(Valid with { PrivateKey = null })).Error.Code);
    }

    [Fact]
    public async Task Wrong_data_or_no_reason_save_nothing()
    {
        AppleCallPushInput[] wrong =
        [
            new(true, "short", Valid.TeamId, Valid.BundleId, false, Pem),
            new(true, Valid.KeyId, "team123456", Valid.BundleId, false, Pem),
            new(true, Valid.KeyId, Valid.TeamId, "com.app/../x", false, Pem),
            new(true, Valid.KeyId, Valid.TeamId, Valid.BundleId, false, "not a key"),
            new(true, Valid.KeyId, Valid.TeamId, Valid.BundleId, false, NewKey(ECCurve.NamedCurves.nistP384)),
        ];
        foreach (var input in wrong)
            Assert.Equal("ApplePush.FieldInvalid", (await SaveAsync(input)).Error.Code);
        Assert.Equal("ApplePush.KeyRequired", (await SaveAsync(Valid with { PrivateKey = " " })).Error.Code);
        Assert.Equal("Platform.ReasonInvalid", (await SaveAsync(Valid, "short")).Error.Code);
        Assert.Null(_accounts.Item);
        Assert.Null(_tester.Last);
    }

    private static string NewKey(ECCurve curve)
    {
        using var key = ECDsa.Create(curve);
        return key.ExportPkcs8PrivateKeyPem();
    }

    private sealed class Accounts : IAppleCallPushAccountRepository
    {
        public AppleCallPushAccount? Item { get; private set; }

        public Task<AppleCallPushAccount?> GetAsync(CancellationToken ct) => Task.FromResult(Item);

        public Task AddAsync(AppleCallPushAccount account, CancellationToken ct)
        {
            Item = account;
            return Task.CompletedTask;
        }
    }

    private sealed class Tester : IAppleCallPushTester
    {
        public AppleCallPushOutcome Outcome { get; set; } = AppleCallPushOutcome.Succeeded;
        public AppleCallPushCredentials? Last { get; private set; }

        public Task<AppleCallPushCheck> TestAsync(AppleCallPushCredentials credentials, CancellationToken ct)
        {
            Last = credentials;
            return Task.FromResult(new AppleCallPushCheck(Outcome));
        }
    }
}
