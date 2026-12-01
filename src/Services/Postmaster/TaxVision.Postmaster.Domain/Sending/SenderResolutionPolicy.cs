namespace TaxVision.Postmaster.Domain.Sending;

/// <summary>
/// Política + derecho + buzón → carril y motivo (03 §8.2). Función pura. <c>SystemOnly</c> y <c>SystemBranded</c>
/// nunca usan un buzón (INV-4); <c>OfficePreferred</c> solo con el derecho <c>email</c> y un buzón de oficina (INV-5).
/// </summary>
public static class SenderResolutionPolicy
{
    /// <param name="defaultMailboxMissing">La oficina eligió un buzón de envío que ya no está conectado.</param>
    public static SenderDecision Resolve(
        SenderPolicy policy,
        bool hasEmailModule,
        bool hasOfficeMailbox,
        bool defaultMailboxMissing = false
    ) =>
        policy switch
        {
            SenderPolicy.SystemBranded => System(SenderDecisionReason.SystemBranded, onBehalf: true),
            SenderPolicy.OfficePreferred when !hasEmailModule => System(SenderDecisionReason.NoEntitlement, true),
            SenderPolicy.OfficePreferred when defaultMailboxMissing => System(
                SenderDecisionReason.DefaultMailboxMissing,
                true
            ),
            SenderPolicy.OfficePreferred when !hasOfficeMailbox => System(SenderDecisionReason.NoMailbox, true),
            SenderPolicy.OfficePreferred => new(DeliveryLane.TenantMailbox, SenderDecisionReason.OfficeMailbox, true),
            SenderPolicy.OfficeOnly => new(DeliveryLane.TenantMailbox, SenderDecisionReason.OfficeOnly, false),
            _ => System(SenderDecisionReason.SystemOnly, onBehalf: false),
        };

    private static SenderDecision System(string reason, bool onBehalf) =>
        new(DeliveryLane.SystemProvider, reason, onBehalf);
}
