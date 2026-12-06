using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Infrastructure.Security;
using TaxVision.Auth.Tests.Application;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F3-L06 contra SQL Server: con la bandera encendida y una versión publicada por otra persona, la siguiente
/// emisión de un operador sin firma sale «solo aviso»; firmar devuelve la sesión completa y una versión nueva vuelve a
/// pedir la firma en la siguiente renovación.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class OperatorAttestationFlowTests : IAsyncLifetime
{
    private readonly Guid _author = Guid.NewGuid();
    private readonly Guid _publisher = Guid.NewGuid();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly CapturingJwtTokenGenerator _jwt = new();
    private User _operator = null!;

    public async Task InitializeAsync()
    {
        // Mismo usuario que deja la aceptación de la invitación (V2-F1-L10) tras enrolar la MFA.
        _operator = User.Register(
            PlatformTenant.Id,
            "Nora",
            "Ops",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;
        var totp = MfaMethod.Create(PlatformTenant.Id, _operator.Id, MfaMethodType.Totp, "cipher", null).Value;
        totp.Confirm();
        _operator.EnableMfa();
        await using var db = NewContext();
        db.Users.Add(_operator);
        db.MfaMethods.Add(totp);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.OperatorAttestations.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.OperatorNoticeVersions.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.MfaMethods.IgnoreQueryFilters().Where(m => m.UserId == _operator.Id).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => user.Id == _operator.Id).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Accepted_operator_must_sign_before_first_full_token()
    {
        var notice = await PublishAsync();

        await using (var db = NewContext())
            await Issuer(db).StartSessionAsync(_operator, "UTC", [], ["pwd"], "Chrome", SessionSurface.Workspace);
        Assert.True(_jwt.AttestationOnly[^1]);

        var signed = await SignAsync(notice, _sessions.Sessions[^1].Id);
        Assert.True(signed.IsSuccess, signed.IsFailure ? signed.Error.Message : null);
        Assert.False(_jwt.AttestationOnly[^1]);

        await using (var db = NewContext())
        {
            Assert.Equal(
                1,
                await db.OperatorAttestations.IgnoreQueryFilters().CountAsync(a => a.UserId == _operator.Id)
            );
            await Issuer(db).StartSessionAsync(_operator, "UTC", [], ["pwd"], "Chrome", SessionSurface.Workspace);
        }
        Assert.False(_jwt.AttestationOnly[^1]);
    }

    [Fact]
    public async Task New_version_forces_signature_on_next_refresh()
    {
        var first = await PublishAsync();
        await using (var db = NewContext())
            await Issuer(db).StartSessionAsync(_operator, "UTC", [], ["pwd"], "Chrome", SessionSurface.Workspace);
        Assert.True((await SignAsync(first, _sessions.Sessions[^1].Id)).IsSuccess);

        await PublishAsync();

        await using (var db = NewContext())
            await Issuer(db)
                .RotateAsync(_sessions.Tokens[^1], _sessions.Sessions[^1], _operator, "UTC", [], ["refresh"]);
        Assert.True(_jwt.AttestationOnly[^1]);
    }

    private async Task<TaxVision.Auth.Domain.Platform.OperatorNoticeVersion> PublishAsync()
    {
        var bus = new FakeMessageBus();
        Guid noticeId;
        await using (var db = NewContext())
        {
            var drafted = await DraftOperatorNoticeHandler.Handle(
                new DraftOperatorNoticeCommand(_author, OperatorNoticeVersionTests.ValidText()),
                new OperatorNoticeRepository(db),
                db,
                bus,
                CancellationToken.None
            );
            Assert.True(drafted.IsSuccess, drafted.IsFailure ? drafted.Error.Message : null);
            noticeId = drafted.Value.Id;
        }

        await using (var db = NewContext())
        {
            var published = await PublishOperatorNoticeHandler.Handle(
                new PublishOperatorNoticeCommand(noticeId, _publisher, "Publishing the confidentiality notice"),
                new OperatorNoticeRepository(db),
                db,
                bus,
                CancellationToken.None
            );
            Assert.True(published.IsSuccess, published.IsFailure ? published.Error.Message : null);
        }

        await using var read = NewContext();
        return await read.OperatorNoticeVersions.IgnoreQueryFilters().SingleAsync(notice => notice.Id == noticeId);
    }

    private async Task<BuildingBlocks.Results.Result<SignOperatorAttestationResponse>> SignAsync(
        TaxVision.Auth.Domain.Platform.OperatorNoticeVersion notice,
        Guid sessionId
    )
    {
        await using var db = NewContext();
        return await SignOperatorAttestationHandler.Handle(
            new SignOperatorAttestationCommand(
                _operator.Id,
                sessionId,
                SessionSurface.Workspace,
                notice.Id,
                "Nora Ops",
                true,
                new PlatformOperatorStamp(_operator.Id, "203.0.113.9", "trace")
            ),
            new UserRepository(db),
            _sessions,
            new TenantRegistry(db),
            new RoleRepository(db),
            new OperatorNoticeRepository(db),
            new OperatorAttestationRepository(db),
            _jwt,
            ApplicationAccessTestKit.Gate(attestation: Requirement(db)),
            new FakeRequestContext(),
            db,
            new FakeMessageBus(),
            CancellationToken.None
        );
    }

    private static OperatorAttestationRequirement Requirement(AuthDbContext db) =>
        new(
            Options.Create(new PlatformAttestationOptions { Enabled = true }),
            new OperatorNoticeRepository(db),
            new OperatorAttestationRepository(db)
        );

    private AuthSessionIssuer Issuer(AuthDbContext db) =>
        new(
            _sessions,
            new PredictableTokenService(),
            _jwt,
            new FakeRequestContext(),
            Options.Create(new RefreshTokenOptions()),
            new MfaRepository(db),
            Options.Create(new MfaOptions { Enforced = true }),
            new NoSessionLocationResolver(),
            Requirement(db)
        );

    // Sin tenant en el contexto, como en el login: los repositorios fijan el de plataforma.
    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenantContext()
        );

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
