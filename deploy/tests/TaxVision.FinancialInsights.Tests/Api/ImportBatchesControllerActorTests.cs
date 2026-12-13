using System.Reflection;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.FinancialInsights.Api.Controllers;
using Xunit;

namespace TaxVision.FinancialInsights.Tests.Api;

/// <summary>SP-36: un operador de plataforma no entra a ImportBatchesController (la oficina sale de su propio token).</summary>
public sealed class ImportBatchesControllerActorTests
{
    [Fact]
    public void Operator_is_rejected() =>
        Assert.NotNull(typeof(ImportBatchesController).GetCustomAttribute<DenyPlatformAdminAttribute>());
}
