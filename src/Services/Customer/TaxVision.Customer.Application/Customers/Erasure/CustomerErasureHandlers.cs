using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Erasure;
using TaxVision.Customer.Domain.Privacy;
using Wolverine;

namespace TaxVision.Customer.Application.Customers.Erasure;

/// <summary>PB-07: bloqueos de §6107 y legal hold, leídos de CloudStorage y Firmas en el momento.</summary>
public static class CustomerErasureChecks
{
    public static async Task<Result<IReadOnlyList<CustomerErasureBlocker>>> EvaluateAsync(
        Guid tenantId,
        Guid customerId,
        ICustomerErasureHoldsClient holds,
        IPrivacyRequestRepository privacy,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var files = await holds.GetFileHoldsAsync(tenantId, customerId, ct);
        var signatures = await holds.GetSignatureHoldsAsync(tenantId, customerId, ct);
        // Sin respuesta no se sabe si hay un hold: no se borra.
        if (files.IsFailure || signatures.IsFailure)
            return Result.Failure<IReadOnlyList<CustomerErasureBlocker>>(CustomerErasureErrors.ChecksUnavailable);

        var settings = await privacy.GetSettingsAsync(ct);
        var lastReturn = Latest(files.Value.LastReturnSignedAtUtc, signatures.Value.LastReturnSignedAtUtc);
        return Result.Success(
            CustomerErasurePolicy.Evaluate(
                files.Value.LegalHolds,
                signatures.Value.LegalHolds,
                lastReturn,
                settings.ReturnRetentionYears,
                nowUtc
            )
        );
    }

    private static DateTime? Latest(DateTime? a, DateTime? b) =>
        a is null ? b
        : b is null ? a
        : a > b ? a
        : b;
}

public static class GetCustomerErasureEligibilityHandler
{
    public static async Task<Result<CustomerErasureEligibilityResponse>> Handle(
        GetCustomerErasureEligibilityQuery query,
        ICustomerRepository customers,
        ICustomerErasureHoldsClient holds,
        IPrivacyRequestRepository privacy,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var customer = await customers.GetSnapshotAsync(query.TenantId, query.CustomerId, ct);
        if (customer is null)
            return Result.Failure<CustomerErasureEligibilityResponse>(
                new Error("Customer.NotFound", "Customer not found.")
            );
        if (customer.IsAnonymized)
            return Result.Success(new CustomerErasureEligibilityResponse(false, true, []));

        var blockers = await CustomerErasureChecks.EvaluateAsync(
            query.TenantId,
            query.CustomerId,
            holds,
            privacy,
            time.GetUtcNow().UtcDateTime,
            ct
        );
        if (blockers.IsFailure)
            return Result.Failure<CustomerErasureEligibilityResponse>(blockers.Error);

        return Result.Success(
            new CustomerErasureEligibilityResponse(
                blockers.Value.Count == 0,
                false,
                blockers.Value.Select(CustomerErasureBlockerResponse.From).ToList()
            )
        );
    }
}

public static class EraseCustomerHandler
{
    public static async Task<Result<CustomerErasureResponse>> Handle(
        EraseCustomerCommand cmd,
        ICustomerRepository customers,
        ICustomerErasureStore erasures,
        ICustomerErasureHoldsClient holds,
        IPrivacyRequestRepository privacy,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var customer = await customers.GetByIdAsync(cmd.TenantId, cmd.CustomerId, ct);
        if (customer is null)
            return Result.Failure<CustomerErasureResponse>(new Error("Customer.NotFound", "Customer not found."));
        if (customer.IsAnonymized)
            return Result.Failure<CustomerErasureResponse>(CustomerErasureErrors.AlreadyErased);

        PrivacyRequest? request = null;
        if (cmd.PrivacyRequestId is { } requestId)
        {
            request = await privacy.GetByIdAsync(cmd.TenantId, requestId, ct);
            if (request is null)
                return Result.Failure<CustomerErasureResponse>(PrivacyRequestErrors.NotFound);
            if (request.CustomerId != cmd.CustomerId)
                return Result.Failure<CustomerErasureResponse>(PrivacyRequestErrors.CustomerMismatch);
        }

        var now = time.GetUtcNow().UtcDateTime;
        var blockers = await CustomerErasureChecks.EvaluateAsync(cmd.TenantId, cmd.CustomerId, holds, privacy, now, ct);
        if (blockers.IsFailure)
            return Result.Failure<CustomerErasureResponse>(blockers.Error);
        if (blockers.Value.Count > 0)
            return Result.Failure<CustomerErasureResponse>(
                CustomerErasureErrors.Blocked(string.Join(" ", blockers.Value.Select(b => b.Reason)))
            );

        // D-82: los correos se leen antes de anonimizar; Postmaster los necesita para encontrar los envíos.
        var emails = await erasures.GetEmailsAsync(cmd.TenantId, cmd.CustomerId, ct);
        var anonymized = customer.Anonymize(cmd.RequestedByUserId, now);
        if (anonymized.IsFailure)
            return Result.Failure<CustomerErasureResponse>(anonymized.Error);

        var started = CustomerErasure.Start(cmd.TenantId, cmd.CustomerId, cmd.RequestedByUserId, now, request?.Id);
        if (started.IsFailure)
            return Result.Failure<CustomerErasureResponse>(started.Error);
        var erasure = started.Value;

        if (request is not null)
        {
            var linked = request.LinkErasure(erasure.Id, now);
            if (linked.IsFailure)
                return Result.Failure<CustomerErasureResponse>(linked.Error);
        }

        await erasures.AddAsync(erasure, ct);
        // Guardar antes de publicar; el borrado de hijos va en la misma transacción del handler.
        await unitOfWork.SaveChangesAsync(ct);
        await erasures.EraseOwnedDataAsync(cmd.TenantId, cmd.CustomerId, ct);

        await bus.PublishAsync(Requested(erasure, correlation.CorrelationId, emails));
        return Result.Success(CustomerErasureResponse.From(erasure));
    }

    internal static CustomerErasureRequestedIntegrationEvent Requested(
        CustomerErasure erasure,
        string correlationId,
        CustomerErasureEmails? emails = null
    ) =>
        new()
        {
            TenantId = erasure.TenantId,
            CorrelationId = correlationId,
            CustomerId = erasure.CustomerId,
            ErasureId = erasure.Id,
            RequestedByUserId = erasure.RequestedByUserId,
            RequestedAtUtc = erasure.RequestedAtUtc,
            Attempt = erasure.Attempt,
            CustomerEmails = emails?.Own,
            SharedCustomerEmails = emails?.Shared,
        };
}

public static class GetCustomerErasureHandler
{
    public static async Task<Result<CustomerErasureResponse>> Handle(
        GetCustomerErasureQuery query,
        ICustomerErasureStore erasures,
        CancellationToken ct
    )
    {
        var erasure = await erasures.GetLatestAsync(query.TenantId, query.CustomerId, ct);
        return erasure is null
            ? Result.Failure<CustomerErasureResponse>(
                new Error("Customer.Erasure.NotFound", "This client has not been deleted.")
            )
            : Result.Success(CustomerErasureResponse.From(erasure));
    }
}

public static class RetryCustomerErasureHandler
{
    public static async Task<Result<CustomerErasureResponse>> Handle(
        RetryCustomerErasureCommand cmd,
        ICustomerErasureStore erasures,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var erasure = await erasures.GetLatestAsync(cmd.TenantId, cmd.CustomerId, ct);
        if (erasure is null)
            return Result.Failure<CustomerErasureResponse>(
                new Error("Customer.Erasure.NotFound", "This client has not been deleted.")
            );

        var retried = erasure.Retry(time.GetUtcNow().UtcDateTime);
        if (retried.IsFailure)
            return Result.Failure<CustomerErasureResponse>(retried.Error);

        await unitOfWork.SaveChangesAsync(ct);
        // Por si la primera vez quedó algo a medias en Customer. Los correos ya no existen: el reintento va sin ellos.
        await erasures.EraseOwnedDataAsync(cmd.TenantId, cmd.CustomerId, ct);
        await bus.PublishAsync(EraseCustomerHandler.Requested(erasure, correlation.CorrelationId));
        return Result.Success(CustomerErasureResponse.From(erasure));
    }
}

/// <summary>PB-07: registra el acuse de cada servicio. Idempotente; un acuse de otra oficina se ignora.</summary>
public static class CustomerErasureStepCompletedConsumer
{
    public static async Task Handle(
        CustomerErasureStepCompletedIntegrationEvent evt,
        ICustomerErasureStore erasures,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var erasure = await erasures.GetForAcknowledgementAsync(evt.TenantId, evt.ErasureId, ct);
        if (erasure is null || erasure.CustomerId != evt.CustomerId)
            return;

        if (
            erasure.RecordStep(
                evt.Service,
                evt.CompletedAtUtc,
                evt.AnonymizedRecords,
                evt.DeletedRecords,
                evt.DeletedFiles,
                evt.Retained
            )
        )
            await unitOfWork.SaveChangesAsync(ct);
    }
}
