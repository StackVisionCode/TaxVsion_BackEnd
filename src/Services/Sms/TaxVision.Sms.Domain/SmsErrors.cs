using BuildingBlocks.Results;

namespace TaxVision.Sms.Domain;

/// <summary>Códigos de error canónicos del dominio SMS. Los códigos de media/proveedor son estables
/// (viajan al caller en `results[].errorCode`) e independientes del proveedor concreto.</summary>
public static class SmsErrors
{
    // Validación de entrada
    public static Error InvalidTenant => new("sms.invalidTenant", "TenantId is required.");
    public static Error InvalidCustomer => new("sms.invalidCustomer", "CustomerId is required.");
    public static Error InvalidDestination => new("sms.invalidDestination", "A valid E.164 destination is required.");
    public static Error InvalidBody => new("sms.invalidBody", "Message body is required.");
    public static Error InvalidIdempotencyKey => new("sms.invalidIdempotencyKey", "IdempotencyKey is invalid.");

    // Visibilidad por asignación: el cliente no es de quien envía. Se rechaza el item, no el lote —
    // mismo criterio que el resto de las validaciones de entrada.
    public static Error CustomerNotAssigned =>
        new("sms.customerNotAssigned", "The customer is not assigned to the sender.");

    // Número escrito a mano sin sms.send_any_number: se rechaza el ítem, no el lote, y no se cobra.
    public static Error ManualNumberNotAllowed =>
        new("sms.manualNumberNotAllowed", "You don't have permission to send SMS to numbers that are not clients.");

    // CA-06: volver a suscribir a mano pide prueba nueva (el texto que aceptó la persona) y quién lo hace.
    public static Error ConsentProofRequired =>
        new("sms.consentProofRequired", "To subscribe this number again, record the consent text the person accepted.");
    public static Error ConsentProofTooLong =>
        new("sms.consentProofTooLong", "The consent text or evidence is too long.");
    public static Error ConsentActorRequired =>
        new("sms.consentActorRequired", "The person recording the consent is required.");

    // Media (estables, agnósticos del proveedor)
    public static Error MediaNotSupported => new("mediaNotSupported", "The selected provider does not support media.");
    public static Error MultipleMediaNotSupported =>
        new("multipleMediaNotSupported", "The provider supports at most one media item.");
    public static Error MediaCountExceeded => new("mediaCountExceeded", "Too many media items for the provider.");
    public static Error MediaTooLarge => new("mediaTooLarge", "A media item exceeds the provider size limit.");
    public static Error MediaTypeNotSupported =>
        new("mediaTypeNotSupported", "A media content type is not supported by the provider.");
    public static Error InvalidMedia => new("sms.invalidMedia", "A media reference is invalid.");

    // Proveedor
    public static Error ProviderRejected => new("providerRejected", "The provider rejected the message.");
    public static Error ProviderUnavailable => new("providerUnavailable", "The provider is unavailable.");

    // Timeout después de pedir el envío: no se sabe si salió. Sin failover ni cobro hasta que se confirme.
    public static Error ProviderOutcomeUnknown =>
        new("sms.providerOutcomeUnknown", "The provider did not confirm whether the message was sent.");

    // Estado
    public static Error InvalidTransition => new("sms.invalidTransition", "Invalid status transition.");

    // Búsqueda
    public static Error MessageNotFound => new("sms.messageNotFound", "SMS message not found.");

    // Cobro money-OUT (Wallet PEP): el envío individual se cobra reservando antes de despachar. Si el Wallet
    // no responde → 503; si no alcanza el saldo → 402 con el faltante. (El envío de campaña NO pasa por acá:
    // ya lo cobró Campaigns.)
    public static Error WalletUnavailable =>
        new("sms.walletUnavailable", "The wallet charge could not be authorized; try again in a few seconds.");

    // PW-28: TaxOffix congeló el monedero; recargar no lo arregla.
    public static Error WalletFrozen =>
        new("sms.walletFrozen", "TaxOffix put your wallet on hold, so nothing was sent. Contact support.");

    public static Error InsufficientFunds(long deficitMicros, string currency) =>
        new Error("sms.insufficientFunds", "Insufficient wallet balance to send.").WithParams(
            ("deficitMicros", deficitMicros),
            ("currency", currency)
        );
}
