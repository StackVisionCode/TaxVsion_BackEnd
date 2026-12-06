using System.Security.Claims;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.PaymentApp.Api.Controllers;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Api;

/// <summary>
/// Las acciones de plataforma responden con el código de la casa: 409 si el estado del recurso no lo permite, 422 si
/// una regla de negocio lo impide, 403 sin actor; la validación de la petición sigue en 400.
/// </summary>
public sealed class PaymentAppAdminErrorStatusTests
{
    [Theory]
    [InlineData("Payment.InvalidState", StatusCodes.Status409Conflict)]
    [InlineData("Payment.LegalHeld", StatusCodes.Status409Conflict)]
    [InlineData("SaaSPayment.InvalidTransition", StatusCodes.Status409Conflict)]
    [InlineData("SaaSPayment.RefundInProgress", StatusCodes.Status409Conflict)]
    [InlineData("SaaSPayment.ReviewAlreadyResolved", StatusCodes.Status409Conflict)]
    [InlineData("WebhookEvent.NotReprocessable", StatusCodes.Status409Conflict)]
    [InlineData("Payment.PermanentFailure", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("Payment.NoDunningForType", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("Payment.RetryRequiresNewPaymentMethod", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("SaaSPayment.RefundExceedsPrincipal", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("SaaSPayment.ActorRequired", StatusCodes.Status403Forbidden)]
    [InlineData("WebhookEvent.NotFound", StatusCodes.Status404NotFound)]
    [InlineData("SaaSPayment.NotFound", StatusCodes.Status404NotFound)]
    [InlineData("Platform.ReasonInvalid", StatusCodes.Status400BadRequest)]
    [InlineData("Payment.InvalidIdempotencyKey", StatusCodes.Status400BadRequest)]
    public async Task Retry_answers_with_the_house_status_code(string code, int expected)
    {
        var bus = new CapturingMessageBus
        {
            Route = _ => Task.FromResult(Result.Failure<SaaSPaymentAdminDetailResponse>(new Error(code, "Rejected."))),
        };
        var controller = new PaymentAppAdminController(bus) { ControllerContext = OperatorContext() };

        var response = await controller.RetryPayment(
            Guid.NewGuid(),
            new PaymentAppAdminController.OperatorActionRequest("Office asked to charge again now.", null),
            "retry-1",
            CancellationToken.None
        );

        Assert.Equal(expected, Assert.IsAssignableFrom<ObjectResult>(response).StatusCode);
    }

    private static ControllerContext OperatorContext() =>
        new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString())], "test")),
            },
        };
}
