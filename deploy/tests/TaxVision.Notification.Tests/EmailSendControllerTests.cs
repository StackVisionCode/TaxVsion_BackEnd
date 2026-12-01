using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Api.Controllers;

namespace TaxVision.Notification.Tests;

/// <summary>
/// SCR-PD (SCR-013): <c>POST /notifications/email/send</c> manda HTML y destinatarios libres; queda solo para
/// servicios internos. Un usuario del CRM no puede llamarlo.
/// </summary>
public sealed class EmailSendControllerTests
{
    [Fact]
    public void Ad_hoc_send_is_only_for_internal_services()
    {
        var action = FindSendAction();
        var controller = action.DeclaringType!;

        var actors = controller.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes;
        Assert.Equal([ActorType.Service], actors);
        Assert.Equal("ServiceOnly", controller.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
    }

    [Fact]
    public void The_crm_controller_no_longer_exposes_it()
    {
        Assert.Null(typeof(EmailSendController).GetMethod("Send"));
    }

    private static MethodInfo FindSendAction() =>
        typeof(EmailSendController)
            .Assembly.GetTypes()
            .SelectMany(t => t.GetMethods())
            .Single(m =>
                m.GetCustomAttribute<HttpPostAttribute>() is { Template: "send" }
                && m.DeclaringType!.GetCustomAttribute<RouteAttribute>()?.Template == "notifications/email"
            );
}
