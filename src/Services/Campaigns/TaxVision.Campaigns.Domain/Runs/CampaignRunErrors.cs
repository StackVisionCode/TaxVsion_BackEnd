using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Runs;

public static class CampaignRunErrors
{
    public static readonly Error TenantRequired = new("CampaignRun.Tenant", "TenantId is required.");
    public static readonly Error CampaignRequired = new("CampaignRun.Campaign", "CampaignId is required.");
    public static readonly Error NoRecipients = new(
        "CampaignRun.NoRecipients",
        "No one in this audience can receive the selected channels."
    );
    public static readonly Error NotFound = new("CampaignRun.NotFound", "Campaign run not found.");
    public static readonly Error RecipientNotFound = new("CampaignRun.RecipientNotFound", "Dispatch unit not found.");
    public static readonly Error NotDispatching = new("CampaignRun.NotDispatching", "The run is not dispatching.");
    public static readonly Error NotCreated = new("CampaignRun.NotCreated", "The run is not waiting for funds.");
    public static readonly Error AlreadyDispatched = new(
        "CampaignRun.AlreadyDispatched",
        "The run already dispatched units and cannot be rejected."
    );

    // PEP money-OUT (F4): el envío se bloquea porque no alcanza el saldo del monedero. Lleva el faltante
    // en params (micros + moneda): el front formatea "faltan $X". Mapeado a 402 Payment Required.
    public static Error InsufficientFunds(long deficitMicros, string currency) =>
        new Error("CampaignRun.InsufficientFunds", "Insufficient wallet balance to send.").WithParams(
            ("deficitMicros", deficitMicros),
            ("currency", currency)
        );

    // PW-28: TaxOffix congeló el monedero; recargar no lo arregla.
    public static readonly Error WalletFrozen = new(
        "CampaignRun.WalletFrozen",
        "TaxOffix put your wallet on hold, so nothing was sent. Contact support."
    );

    // La fuente "Clients" no se pudo leer completa: fail-closed, no se envía a una parte. Transitorio (503).
    public static readonly Error AudienceIncomplete = new(
        "CampaignRun.AudienceIncomplete",
        "The client directory did not respond completely; try again in a few seconds."
    );

    // El Wallet no respondió al autorizar el cobro: fail-closed, el envío no sale. Transitorio (503).
    public static readonly Error WalletUnavailable = new(
        "CampaignRun.WalletUnavailable",
        "The wallet charge could not be authorized; try again in a few seconds."
    );
}
