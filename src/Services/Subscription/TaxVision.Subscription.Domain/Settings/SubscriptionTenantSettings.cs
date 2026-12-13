using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Settings;

/// <summary>
/// Políticas comerciales por tenant que alguna regla lee (tope de seats, add-ons, pausa de
/// renovación de seats). Una instancia por tenant. Toda actualización pasa por
/// <see cref="ApplyPatch"/>, que valida cada campo tocado antes de aplicarlo.
/// </summary>
public sealed class SubscriptionTenantSettings : TenantEntity
{
    public int? MaxSeatsAllowed { get; private set; }
    public bool AllowAddons { get; private set; } = true;
    public bool PauseSeatRenewalsWhenBaseSuspended { get; private set; } = true;

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    private SubscriptionTenantSettings() { }

    public static Result<SubscriptionTenantSettings> Default(Guid tenantId, Guid actorUserId, DateTime nowUtc)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<SubscriptionTenantSettings>(
                new Error("SubscriptionSettings.InvalidTenant", "TenantId is required.")
            );

        var settings = new SubscriptionTenantSettings
        {
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
        };
        settings.SetTenant(tenantId);
        return Result.Success(settings);
    }

    public Result ApplyPatch(SubscriptionSettingsPatch patch, Guid actorUserId, DateTime nowUtc)
    {
        var validation = ValidatePatch(patch);
        if (validation.IsFailure)
            return validation;

        Apply(patch);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    private static Result ValidatePatch(SubscriptionSettingsPatch patch)
    {
        if (!patch.ClearMaxSeatsAllowed && patch.MaxSeatsAllowed is < 0)
            return Result.Failure(
                new Error("SubscriptionSettings.InvalidMaxSeats", "MaxSeatsAllowed cannot be negative.")
            );

        return Result.Success();
    }

    private void Apply(SubscriptionSettingsPatch patch)
    {
        if (patch.ClearMaxSeatsAllowed)
            MaxSeatsAllowed = null;
        else if (patch.MaxSeatsAllowed is { } maxSeats)
            MaxSeatsAllowed = maxSeats;

        if (patch.AllowAddons is { } allowAddons)
            AllowAddons = allowAddons;

        if (patch.PauseSeatRenewalsWhenBaseSuspended is { } pauseSeats)
            PauseSeatRenewalsWhenBaseSuspended = pauseSeats;
    }

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
