using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Application.PlatformConsole;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F4-L01: política MFA de la oficina de plataforma. El operador cambia los días de dispositivo de confianza; la
/// obligatoriedad no se toca (SEC-14). Cada cambio deja auditoría con el sello del operador.
/// </summary>
public sealed class PlatformMfaPolicyTests
{
    private readonly InMemoryMfaRepository _mfa = new();
    private readonly FakeAuthAuditWriter _audit = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Trusted_device_days_change_with_operator_audit()
    {
        var result = await UpdateAsync(14, "Shorter trust window for operators");

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(14, result.Value.TrustedDeviceDays);
        Assert.Equal(PlatformTenant.Id, _mfa.Policy!.Id);
        Assert.Equal(14, _mfa.Policy.TrustedDeviceDays);
        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(AuthOperatorAudit.PlatformMfaPolicyUpdated, audit.Action);
        Assert.Equal("Shorter trust window for operators", audit.Reason);
        Assert.Contains("\"trustedDeviceDays\":30", audit.BeforeJson);
        Assert.Contains("\"trustedDeviceDays\":14", audit.AfterJson);
        Assert.Equal(AuthAuditAction.MfaPolicyUpdated, Assert.Single(_audit.Logs).Action);
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
    }

    // SEC-14: ninguna política apaga el segundo factor del operador; tampoco esta.
    [Fact]
    public async Task Mfa_stays_required_for_operators()
    {
        var result = await UpdateAsync(7, "Shorter trust window for operators");

        Assert.True(result.Value.Required);
        Assert.True(_mfa.Policy!.RequiresFor(UserActorType.PlatformAdmin));
        Assert.False(_mfa.Policy.RequireForEmployees);
        Assert.False(_mfa.Policy.RequireForCustomerPortal);
    }

    [Fact]
    public async Task A_short_reason_is_refused_without_saving()
    {
        var result = await UpdateAsync(14, "ok");

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Null(_mfa.Policy);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Days_out_of_range_are_refused_by_the_domain()
    {
        var result = await UpdateAsync(0, "Shorter trust window for operators");

        Assert.Equal("MfaPolicy.TrustedDeviceDays", result.Error.Code);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Reading_without_a_saved_policy_shows_the_defaults()
    {
        var result = await GetPlatformMfaPolicyHandler.Handle(
            new GetPlatformMfaPolicyQuery(),
            _mfa,
            CancellationToken.None
        );

        Assert.True(result.Value.Required);
        Assert.Equal(30, result.Value.TrustedDeviceDays);
        Assert.Equal(TenantMfaPolicy.MaxTrustedDeviceDays, result.Value.MaxTrustedDeviceDays);
    }

    private Task<BuildingBlocks.Results.Result<PlatformMfaPolicyView>> UpdateAsync(int days, string reason) =>
        UpdatePlatformMfaPolicyHandler.Handle(
            new UpdatePlatformMfaPolicyCommand(
                days,
                reason,
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            _mfa,
            _audit,
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            _unitOfWork,
            _bus,
            CancellationToken.None
        );
}
