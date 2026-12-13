using System.Reflection;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Notes.Api.Controllers;
using Xunit;

namespace TaxVision.Notes.Tests.Api;

/// <summary>SP-36: un operador de plataforma no entra a NotesController (la oficina sale de su propio token).</summary>
public sealed class NotesControllerActorTests
{
    [Fact]
    public void Operator_is_rejected() =>
        Assert.NotNull(typeof(NotesController).GetCustomAttribute<DenyPlatformAdminAttribute>());
}
