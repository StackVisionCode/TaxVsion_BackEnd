using System.Reflection;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Application;

public sealed class PlanGuardTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task UserLimitReached_keeps_the_message_and_sends_plan_and_limit_in_params()
    {
        var limits = TenantPlanLimits.Create(TenantId, "pro", 5, 10, 0, "[]");

        var result = await PlanGuard.EnsureSeatAvailableAsync(
            TenantId,
            Stub.Create<ITenantPlanLimitsStore>(_ => Task.FromResult<TenantPlanLimits?>(limits)),
            Stub.Create<IUserRepository>(_ => Task.FromResult(3)),
            Stub.Create<IInvitationRepository>(_ => Task.FromResult(2))
        );

        Assert.Equal("Plan.UserLimitReached", result.Error.Code);
        Assert.Equal(
            "Plan 'pro' allows up to 5 users. Purchase more seats or upgrade your plan.",
            result.Error.Message
        );
        Assert.Equal("pro", result.Error.Params?["planCode"]);
        Assert.Equal(5, result.Error.Params?["maxUsers"]);
    }

    // Doble mínimo: responde igual a cualquier método (aquí solo se llama a uno por interfaz).
    private class Stub : DispatchProxy
    {
        private Func<MethodInfo, object?> _answer = _ => null;

        public static T Create<T>(Func<MethodInfo, object?> answer)
            where T : class
        {
            var proxy = Create<T, Stub>();
            ((Stub)(object)proxy)._answer = answer;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _answer(targetMethod!);
    }
}
