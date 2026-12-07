using BuildingBlocks.Results;
using BuildingBlocks.Web.Results;

namespace TaxVision.PaymentApp.Api.Common;

/// <summary>
/// Códigos propios de las acciones de plataforma de PaymentApp: 409 si el estado del recurso no admite la acción, 422 si
/// una regla de negocio la impide, 403 sin actor. El resto (validación en 400 incluida) cae al mapeo común.
/// </summary>
public static class PaymentAppErrorHttpMapping
{
    public static int ToPaymentAppHttpStatusCode(this Error error) =>
        error.Code switch
        {
            "WebhookEvent.NotFound" => StatusCodes.Status404NotFound,
            "Payment.InvalidState"
            or "Payment.LegalHeld"
            or "SaaSPayment.InvalidTransition"
            or "SaaSPayment.AlreadyFailed"
            or "SaaSPayment.NotTerminal"
            or "SaaSPayment.RefundInProgress"
            or "SaaSPayment.RefundRequestResolved"
            or "SaaSPayment.ReviewNotRequired"
            or "SaaSPayment.ReviewAlreadyResolved"
            or "SaaSPayment.ChargebackAlreadyResolved"
            or "Receipt.NotReady"
            or "WebhookEvent.InvalidTransition"
            or "WebhookEvent.NotReprocessable" => StatusCodes.Status409Conflict,
            "Payment.PermanentFailure"
            or "Payment.NoDunningForType"
            or "Payment.RetryRequiresNewPaymentMethod"
            or "SaaSPayment.RefundExceedsPrincipal"
            or "SaaSPayment.NoChargeReference"
            or "SaaSPayment.NotOnboarding"
            or "SaaSPayment.NotOnboardingInitial" => StatusCodes.Status422UnprocessableEntity,
            "SaaSPayment.ActorRequired" or "PaymentMethodOverride.ActorRequired" or "PlatformProvider.ActorRequired" =>
                StatusCodes.Status403Forbidden,
            "PlatformProvider.EncryptionKeyMissing" or "PlatformProvider.Unreachable" =>
                StatusCodes.Status503ServiceUnavailable,
            "PlatformProvider.NotSupported" => StatusCodes.Status404NotFound,
            "PlatformProvider.LiveNotConfirmed" or "PlatformProvider.CredentialsRejected" =>
                StatusCodes.Status422UnprocessableEntity,
            "PlatformProvider.UnknownField"
            or "PlatformProvider.FieldRequired"
            or "PlatformProvider.FieldInvalid"
            or "Platform.ReasonRequired"
            or "Platform.ReasonInvalid" => StatusCodes.Status400BadRequest,
            _ => error.ToHttpStatusCode(),
        };
}
