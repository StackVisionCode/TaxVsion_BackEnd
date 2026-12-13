using System.Globalization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Application.Platform;
using TaxVision.Campaigns.Domain.Consent;
using Wolverine;

namespace TaxVision.Campaigns.Application.Consent;

/// <summary><c>GET /campaigns/platform/marketing-consent-policy</c>: valores vigentes y sus topes legales.</summary>
public sealed record MarketingConsentPolicyResponse(
    bool SmsProofRequired,
    string SmsWindowOpens,
    string SmsWindowCloses,
    string FallbackWindowOpens,
    string FallbackWindowCloses,
    string FallbackTimeZone,
    string LegalOpens,
    string LegalCloses,
    string FallbackLegalOpens,
    string FallbackLegalCloses,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedBy,
    int PurgedProofRetentionYears,
    int MinPurgedProofRetentionYears,
    int MaxPurgedProofRetentionYears
)
{
    public static MarketingConsentPolicyResponse From(MarketingConsentPolicy policy, bool stored) =>
        new(
            policy.SmsProofRequired,
            Format(policy.SmsWindowOpens),
            Format(policy.SmsWindowCloses),
            Format(policy.FallbackWindowOpens),
            Format(policy.FallbackWindowCloses),
            MarketingConsentRules.FallbackZoneId,
            Format(MarketingConsentRules.LegalOpens),
            Format(MarketingConsentRules.LegalCloses),
            Format(MarketingConsentRules.FallbackLegalOpens),
            Format(MarketingConsentRules.FallbackLegalCloses),
            stored ? policy.UpdatedAtUtc : null,
            stored ? policy.UpdatedBy : null,
            policy.PurgedProofRetentionYears,
            MarketingConsentRules.MinPurgedProofRetentionYears,
            MarketingConsentRules.MaxPurgedProofRetentionYears
        );

    internal static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Un cambio del historial de la política.</summary>
public sealed record MarketingConsentPolicyChangeItem(
    string Setting,
    string Before,
    string After,
    string Reason,
    Guid ChangedBy,
    DateTime AtUtc
);

public sealed record GetMarketingConsentPolicyQuery;

public static class GetMarketingConsentPolicyHandler
{
    public static async Task<MarketingConsentPolicyResponse> Handle(
        GetMarketingConsentPolicyQuery query,
        IMarketingConsentPolicyRepository policies,
        CancellationToken ct
    )
    {
        var stored = await policies.GetAsync(ct);
        return MarketingConsentPolicyResponse.From(
            stored ?? MarketingConsentPolicy.CreateDefault(DateTime.UtcNow),
            stored is not null
        );
    }
}

public sealed record ListMarketingConsentPolicyChangesQuery(int Take);

public static class ListMarketingConsentPolicyChangesHandler
{
    private const int MaxTake = 200;

    public static async Task<IReadOnlyList<MarketingConsentPolicyChangeItem>> Handle(
        ListMarketingConsentPolicyChangesQuery query,
        IMarketingConsentPolicyRepository policies,
        CancellationToken ct
    ) =>
        [
            .. (await policies.ListChangesAsync(Math.Clamp(query.Take, 1, MaxTake), ct)).Select(
                c => new MarketingConsentPolicyChangeItem(c.Setting, c.Before, c.After, c.Reason, c.ChangedBy, c.AtUtc)
            ),
        ];
}

/// <summary>
/// PlatformAdmin cambia la política con un motivo. Lo que no viene queda igual; cada valor pasa por su método con
/// topes legales y deja historial. La prueba de SMS no se puede apagar. D-79: también los años que se guarda la
/// prueba de una oficina purgada.
/// </summary>
public sealed record ChangeMarketingConsentPolicyCommand(
    string? Reason,
    Guid ActorUserId,
    bool? SmsProofRequired = null,
    TimeOnly? SmsWindowOpens = null,
    TimeOnly? SmsWindowCloses = null,
    TimeOnly? FallbackWindowOpens = null,
    TimeOnly? FallbackWindowCloses = null,
    PlatformOperatorStamp? Operator = null,
    int? PurgedProofRetentionYears = null
);

public static class ChangeMarketingConsentPolicyHandler
{
    public static async Task<Result<MarketingConsentPolicyResponse>> Handle(
        ChangeMarketingConsentPolicyCommand command,
        IMarketingConsentPolicyRepository policies,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Todo se valida antes de tocar la política: Wolverine guarda el DbContext aunque el handler falle.
        var allowed = MarketingConsentPolicy.ValidateChange(command.Reason, command.ActorUserId);
        if (allowed.IsFailure)
            return Result.Failure<MarketingConsentPolicyResponse>(allowed.Error);
        if (command.SmsProofRequired is { } required)
        {
            var proof = MarketingConsentPolicy.ValidateSmsProofRequired(required);
            if (proof.IsFailure)
                return Result.Failure<MarketingConsentPolicyResponse>(proof.Error);
        }
        if (command.PurgedProofRetentionYears is { } years)
        {
            var retention = MarketingConsentRules.ValidatePurgedProofRetention(years);
            if (retention.IsFailure)
                return Result.Failure<MarketingConsentPolicyResponse>(retention.Error);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? MarketingConsentPolicy.CreateDefault(now);
        var before = policy.Rules;
        var smsOpens = command.SmsWindowOpens ?? before.SmsWindowOpens;
        var smsCloses = command.SmsWindowCloses ?? before.SmsWindowCloses;
        var fallbackOpens = command.FallbackWindowOpens ?? before.FallbackWindowOpens;
        var fallbackCloses = command.FallbackWindowCloses ?? before.FallbackWindowCloses;
        var sms = MarketingConsentRules.ValidateSmsWindow(smsOpens, smsCloses);
        if (sms.IsFailure)
            return Result.Failure<MarketingConsentPolicyResponse>(sms.Error);
        var fallback = MarketingConsentRules.ValidateFallbackWindow(fallbackOpens, fallbackCloses);
        if (fallback.IsFailure)
            return Result.Failure<MarketingConsentPolicyResponse>(fallback.Error);

        var after = before with
        {
            SmsWindowOpens = smsOpens,
            SmsWindowCloses = smsCloses,
            FallbackWindowOpens = fallbackOpens,
            FallbackWindowCloses = fallbackCloses,
            PurgedProofRetentionYears = command.PurgedProofRetentionYears ?? before.PurgedProofRetentionYears,
        };
        if (after == before)
            return Result.Failure<MarketingConsentPolicyResponse>(MarketingConsentPolicyErrors.NoChange);
        // El registro del operador se arma antes de tocar la política y sale después de guardar.
        var audit = CampaignsOperatorAudit.Build(
            command.Operator,
            CampaignsOperatorAudit.MarketingConsentPolicyChanged,
            CampaignsOperatorAudit.MarketingConsentPolicyResource,
            "marketing-consent-policy",
            Snapshot(before),
            Snapshot(after),
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<MarketingConsentPolicyResponse>(audit.Error);

        var reason = command.Reason!;
        if (smsOpens != before.SmsWindowOpens || smsCloses != before.SmsWindowCloses)
            policy.ChangeSmsWindow(smsOpens, smsCloses, reason, command.ActorUserId, now);
        if (fallbackOpens != before.FallbackWindowOpens || fallbackCloses != before.FallbackWindowCloses)
            policy.ChangeFallbackWindow(fallbackOpens, fallbackCloses, reason, command.ActorUserId, now);
        if (after.PurgedProofRetentionYears != before.PurgedProofRetentionYears)
            policy.ChangePurgedProofRetention(after.PurgedProofRetentionYears, reason, command.ActorUserId, now);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await CampaignsOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(MarketingConsentPolicyResponse.From(policy, stored: true));
    }

    private static object Snapshot(MarketingConsentRules rules) =>
        new
        {
            smsProofRequired = rules.SmsProofRequired,
            smsWindowOpens = MarketingConsentPolicyResponse.Format(rules.SmsWindowOpens),
            smsWindowCloses = MarketingConsentPolicyResponse.Format(rules.SmsWindowCloses),
            fallbackWindowOpens = MarketingConsentPolicyResponse.Format(rules.FallbackWindowOpens),
            fallbackWindowCloses = MarketingConsentPolicyResponse.Format(rules.FallbackWindowCloses),
            purgedProofRetentionYears = rules.PurgedProofRetentionYears,
        };
}
