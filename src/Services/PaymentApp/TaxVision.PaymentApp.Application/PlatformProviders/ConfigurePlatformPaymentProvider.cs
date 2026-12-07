using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Common;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.PaymentApp.Application.PlatformProviders;

public sealed record ConfigurePlatformPaymentProviderCommand(
    PaymentProviderCode Code,
    IReadOnlyDictionary<string, string?> Values,
    bool ConfirmLive,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class ConfigurePlatformPaymentProviderHandler
{
    public static async Task<Result<PlatformPaymentProviderAdminResponse>> Handle(
        ConfigurePlatformPaymentProviderCommand command,
        IPlatformPaymentProviderRepository providers,
        IPlatformProviderSecretCipher cipher,
        IPlatformProviderConnectionTester tester,
        IPaymentAuditLogWriter audit,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider time,
        CancellationToken ct
    )
    {
        if (!cipher.IsAvailable)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(
                PlatformPaymentProviderAdminErrors.EncryptionKeyMissing
            );

        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(reason.Error);

        var definition = PlatformPaymentProviderDefinitions.For(command.Code);
        if (definition is null)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(PlatformProviderErrors.NotSupported);

        var now = time.GetUtcNow().UtcDateTime;
        var values = Normalize(command.Values);
        var existing = await providers.GetAsync(command.Code, ct);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(PlatformProviderErrors.ActorRequired);

        // Se prueba antes de tocar el agregado: con AutoApplyTransactions, un cambio en memoria se guardaría igual.
        var change = PlatformPaymentProvider.Validate(existing, command.Code, values, command.ConfirmLive);
        if (change.IsFailure)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(change.Error);

        var verified = await PlatformProviderCandidate.VerifyAsync(
            definition,
            existing,
            change.Value,
            cipher,
            tester,
            ct
        );
        if (verified.IsFailure)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(verified.Error);

        var modeBefore = existing?.Mode;
        var versionBefore = existing?.CredentialsVersion ?? 0;

        // Solo nombres de campos y modo: nunca valores.
        var after = new
        {
            mode = change.Value.Mode.ToString(),
            modeBefore = modeBefore?.ToString(),
            credentialsVersion = versionBefore + 1,
            changedFields = change.Value.Values.Keys.Order(StringComparer.Ordinal).ToList(),
        };
        var operatorAudit = PaymentAppOperatorAudit.Build(
            command.Operator,
            PaymentAppOperatorAudit.PlatformProviderConfigured,
            PaymentAppOperatorAudit.PlatformProviderResource,
            command.Code.ToString(),
            after: after,
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(operatorAudit.Error);

        var configured = PlatformPaymentProvider.Configure(
            existing,
            command.Code,
            values,
            command.ConfirmLive,
            cipher.Protect,
            command.ActorUserId,
            now
        );
        if (configured.IsFailure)
            return Result.Failure<PlatformPaymentProviderAdminResponse>(configured.Error);

        var provider = configured.Value;
        if (provider.CredentialsVersion == versionBefore)
            return Result.Success(PlatformPaymentProviderAdminMapping.ToResponse(definition, provider, true, now));

        if (existing is null)
            await providers.AddAsync(provider, ct);
        await AuditEntryFactory.AppendAsync(
            audit,
            Guid.Empty,
            nameof(PlatformPaymentProvider),
            provider.Id,
            PaymentAuditAction.PlatformProviderConfigured,
            command.ActorUserId,
            correlation.CorrelationId,
            before: new { mode = modeBefore?.ToString(), credentialsVersion = versionBefore },
            after: after,
            reason: reason.Value.Value,
            now,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await PaymentAppOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(PlatformPaymentProviderAdminMapping.ToResponse(definition, provider, true, now));
    }

    // Las URL se guardan sin barra final (los adapters la agregan).
    private static Dictionary<string, string?> Normalize(IReadOnlyDictionary<string, string?> values) =>
        values.ToDictionary(
            pair => pair.Key,
            pair => pair.Key == PlatformProviderFields.BaseUrl ? pair.Value?.Trim().TrimEnd('/') : pair.Value,
            StringComparer.Ordinal
        );
}
