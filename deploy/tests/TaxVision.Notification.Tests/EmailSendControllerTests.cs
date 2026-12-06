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

    // NR-18: el historial de correos de la oficina (destinatarios y asuntos) no admite al operador de plataforma.
    [Theory]
    [InlineData(nameof(EmailSendController.List))]
    [InlineData(nameof(EmailSendController.GetById))]
    public void The_outbound_history_denies_the_platform_operator(string action)
    {
        var method = typeof(EmailSendController).GetMethod(action)!;

        Assert.True(
            method.IsDefined(typeof(DenyPlatformAdminAttribute), inherit: true)
                || typeof(EmailSendController).IsDefined(typeof(DenyPlatformAdminAttribute), inherit: true)
        );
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
