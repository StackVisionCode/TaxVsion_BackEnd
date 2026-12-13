using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>SP-23 (D-23): los Términos de la oficina los acepta solo un administrador de la oficina.</summary>
public sealed class TermsControllerTests
{
    private static MethodInfo Endpoint(string name) =>
        typeof(TermsController).GetMethod(name, BindingFlags.Public | BindingFlags.Instance)
        ?? throw new InvalidOperationException($"TermsController.{name} no existe.");

    [Fact]
    public void Only_an_office_administrator_accepts_for_the_office()
    {
        var accept = Endpoint(nameof(TermsController.Accept));
        var declared = accept.GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(declared);
        Assert.Equal([ActorType.TenantAdmin], declared!.ActorTypes);
        Assert.NotNull(accept.GetCustomAttribute<DenyPlatformAdminAttribute>());
    }

    /// <summary>F0-18: cada persona acepta lo suyo; el operador de TaxOffix no acepta por nadie.</summary>
    [Fact]
    public void Each_person_accepts_their_own_terms()
    {
        var accept = Endpoint(nameof(TermsController.AcceptMine));

        Assert.Equal(
            [ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.CustomerPortal],
            accept.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );
        Assert.NotNull(accept.GetCustomAttribute<DenyPlatformAdminAttribute>());
        Assert.Equal(["TermsVersionId"], typeof(AcceptMyTermsRequest).GetProperties().Select(p => p.Name));
    }

    [Fact]
    public void Everyone_in_the_office_can_still_read_the_status()
    {
        var declared = typeof(TermsController).GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(declared);
        Assert.Contains(ActorType.TenantEmployee, declared!.ActorTypes);
        Assert.Contains(ActorType.CustomerPortal, declared.ActorTypes);
        Assert.Null(Endpoint(nameof(TermsController.Status)).GetCustomAttribute<AllowActorTypesAttribute>());
    }
}
