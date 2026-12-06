using TaxVision.Auth.Application.Mfa.Commands;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Con la cuenta asegurada, la contraseña vieja tampoco sirve para tocar el MFA (I-2).</summary>
public sealed class MfaManagementCommandsTests
{
    [Fact]
    public async Task Disabling_mfa_with_the_password_of_a_secured_account_is_refused()
    {
        var world = new AccountSessionFixture();
        var mfa = new InMemoryMfaRepository();
        mfa.Enroll(world.Admin);
        world.Admin.Secure();

        var result = await DisableMfaHandler.Handle(
            new DisableMfaCommand(world.Admin.Id, "secret"),
            world.Users,
            mfa,
            new PrefixedPasswordHasher(),
            world.Audit,
            world.Request,
            world.Correlation,
            world.UnitOfWork,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.True(world.Admin.MfaEnabled);
    }

    [Fact]
    public async Task Regenerating_recovery_codes_with_the_password_of_a_secured_account_is_refused()
    {
        var world = new AccountSessionFixture();
        var mfa = new InMemoryMfaRepository();
        mfa.Enroll(world.Admin);
        world.Admin.Secure();

        var result = await RegenerateRecoveryCodesHandler.Handle(
            new RegenerateRecoveryCodesCommand(world.Admin.Id, "secret"),
            world.Users,
            mfa,
            new PrefixedPasswordHasher(),
            world.TokenService,
            new CodeTotp(),
            new PlainProtector(),
            world.Audit,
            world.Request,
            world.Correlation,
            world.UnitOfWork,
            CancellationToken.None
        );

        Assert.Equal("Auth.Invalid", result.Error.Code);
        Assert.Single(mfa.Codes);
    }

    // Al operador, la contraseña sola no le da códigos nuevos: también el código del autenticador.
    [Theory]
    [InlineData(null, false)]
    [InlineData("000000", false)]
    [InlineData(CodeTotp.Code, true)]
    public async Task An_operator_needs_the_authenticator_code_to_regenerate_recovery_codes(string? code, bool allowed)
    {
        var world = new AccountSessionFixture(TaxVision.Auth.Domain.Users.UserActorType.PlatformAdmin);
        var mfa = new InMemoryMfaRepository();
        mfa.Enroll(world.Admin);

        var result = await RegenerateRecoveryCodesHandler.Handle(
            new RegenerateRecoveryCodesCommand(world.Admin.Id, "secret", code),
            world.Users,
            mfa,
            new PrefixedPasswordHasher(),
            world.TokenService,
            new CodeTotp(),
            new PlainProtector(),
            world.Audit,
            world.Request,
            world.Correlation,
            world.UnitOfWork,
            CancellationToken.None
        );

        Assert.Equal(allowed, result.IsSuccess);
        if (!allowed)
            Assert.Equal("Auth.MfaInvalid", result.Error.Code);
    }

    private sealed class CodeTotp : TaxVision.Auth.Application.Abstractions.ITotpService
    {
        public long? MatchStep(string base32Secret, string code, DateTime utcNow) =>
            ValidateCode(base32Secret, code, utcNow) ? (long)(utcNow - DateTime.UnixEpoch).TotalSeconds / 30 : null;

        public const string Code = "246810";

        public string GenerateSecret() => throw new NotSupportedException();

        public string BuildOtpAuthUri(string accountName, string base32Secret, string issuer) =>
            throw new NotSupportedException();

        public bool ValidateCode(string base32Secret, string code, DateTime utcNow) => code == Code;
    }

    private sealed class PlainProtector : BuildingBlocks.Security.ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public bool TryUnprotect(
            string? protectedValue,
            out string plaintext,
            out BuildingBlocks.Security.SecretUnprotectFailure failure
        )
        {
            plaintext = protectedValue ?? string.Empty;
            failure = BuildingBlocks.Security.SecretUnprotectFailure.None;
            return protectedValue is not null;
        }
    }
}
