using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Platform;
using TaxVision.Customer.Domain.Privacy;
using Wolverine;

namespace TaxVision.Customer.Application.Privacy;

public sealed record ListPrivacyRequestsQuery(Guid TenantId, bool IncludeClosed);

public sealed record ReceivePrivacyRequestCommand(
    Guid TenantId,
    Guid UserId,
    PrivacyRequestKind Kind,
    Guid CustomerId,
    DateOnly ReceivedOn,
    string? Details
);

public sealed record ChangePrivacyRequestStatusCommand(
    Guid TenantId,
    Guid UserId,
    Guid RequestId,
    PrivacyRequestStatus Status,
    string? Response
);

public sealed record GetPrivacySettingsQuery;

/// <summary>PB-14: <c>ArchivedClientReviewYears</c> nulo conserva el valor actual.</summary>
public sealed record UpdatePrivacySettingsCommand(
    int RequestDeadlineDays,
    int ReturnRetentionYears,
    PlatformOperatorStamp? Operator = null,
    int? ArchivedClientReviewYears = null
);

/// <summary>PB-08: <c>Subject</c> dice si es de un cliente o de un miembro del equipo (<c>StaffUserId</c>, <c>StaffEmail</c>).</summary>
public sealed record PrivacyRequestResponse(
    Guid Id,
    PrivacyRequestKind Kind,
    Guid? CustomerId,
    string CustomerDisplayName,
    string? Details,
    DateOnly ReceivedOn,
    DateOnly DueOn,
    PrivacyRequestStatus Status,
    string? Response,
    DateTime? RespondedAtUtc,
    Guid? ErasureId,
    DateTime CreatedAtUtc,
    bool IsOverdue,
    PrivacyRequestSubject Subject = PrivacyRequestSubject.Client,
    Guid? StaffUserId = null,
    string? StaffEmail = null
)
{
    public static PrivacyRequestResponse From(PrivacyRequest request, string customerDisplayName, DateOnly today) =>
        new(
            request.Id,
            request.Kind,
            request.CustomerId,
            request.Subject == PrivacyRequestSubject.StaffMember
                ? request.StaffDisplayName ?? string.Empty
                : customerDisplayName,
            request.Details,
            request.ReceivedOn,
            request.DueOn,
            request.Status,
            request.Response,
            request.RespondedAtUtc,
            request.ErasureId,
            request.CreatedAtUtc,
            request.IsOverdue(today),
            request.Subject,
            request.StaffUserId,
            request.StaffEmail
        );
}

public sealed record PrivacySettingsResponse(
    int RequestDeadlineDays,
    int ReturnRetentionYears,
    DateTime? UpdatedAtUtc,
    int ArchivedClientReviewYears = PrivacySettings.DefaultArchivedClientReviewYears
)
{
    public static PrivacySettingsResponse From(PrivacySettings settings) =>
        new(
            settings.RequestDeadlineDays,
            settings.ReturnRetentionYears,
            settings.UpdatedAtUtc,
            settings.ArchivedClientReviewYears
        );
}

public static class ListPrivacyRequestsHandler
{
    public static async Task<IReadOnlyList<PrivacyRequestResponse>> Handle(
        ListPrivacyRequestsQuery query,
        IPrivacyRequestRepository repository,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var rows = await repository.ListAsync(query.TenantId, query.IncludeClosed, ct);
        return rows.Select(r => PrivacyRequestResponse.From(r.Request, r.CustomerDisplayName, today)).ToList();
    }
}

public static class ReceivePrivacyRequestHandler
{
    public static async Task<Result<PrivacyRequestResponse>> Handle(
        ReceivePrivacyRequestCommand cmd,
        IPrivacyRequestRepository repository,
        ICustomerRepository customers,
        IUnitOfWork unitOfWork,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var customer = await customers.GetSnapshotAsync(cmd.TenantId, cmd.CustomerId, ct);
        if (customer is null)
            return Result.Failure<PrivacyRequestResponse>(new Error("Customer.NotFound", "Customer not found."));

        var now = time.GetUtcNow().UtcDateTime;
        var settings = await repository.GetSettingsAsync(ct);
        var created = PrivacyRequest.Receive(
            cmd.TenantId,
            cmd.Kind,
            cmd.CustomerId,
            cmd.Details,
            cmd.ReceivedOn,
            settings.RequestDeadlineDays,
            cmd.UserId,
            now
        );
        if (created.IsFailure)
            return Result.Failure<PrivacyRequestResponse>(created.Error);

        await repository.AddAsync(created.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(
            PrivacyRequestResponse.From(created.Value, customer.DisplayName, DateOnly.FromDateTime(now))
        );
    }
}

public static class ChangePrivacyRequestStatusHandler
{
    public static async Task<Result<PrivacyRequestResponse>> Handle(
        ChangePrivacyRequestStatusCommand cmd,
        IPrivacyRequestRepository repository,
        ICustomerRepository customers,
        IUnitOfWork unitOfWork,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var request = await repository.GetByIdAsync(cmd.TenantId, cmd.RequestId, ct);
        if (request is null)
            return Result.Failure<PrivacyRequestResponse>(PrivacyRequestErrors.NotFound);

        var now = time.GetUtcNow().UtcDateTime;
        var changed = request.ChangeStatus(cmd.Status, cmd.Response, cmd.UserId, now);
        if (changed.IsFailure)
            return Result.Failure<PrivacyRequestResponse>(changed.Error);

        await unitOfWork.SaveChangesAsync(ct);
        var customer = request.CustomerId is { } customerId
            ? await customers.GetSnapshotAsync(cmd.TenantId, customerId, ct)
            : null;
        return Result.Success(
            PrivacyRequestResponse.From(request, customer?.DisplayName ?? string.Empty, DateOnly.FromDateTime(now))
        );
    }
}

public static class GetPrivacySettingsHandler
{
    public static async Task<PrivacySettingsResponse> Handle(
        GetPrivacySettingsQuery query,
        IPrivacyRequestRepository repository,
        CancellationToken ct
    ) => PrivacySettingsResponse.From(await repository.GetSettingsAsync(ct));
}

public static class UpdatePrivacySettingsHandler
{
    public static async Task<Result<PrivacySettingsResponse>> Handle(
        UpdatePrivacySettingsCommand cmd,
        IPrivacyRequestRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var settings = await repository.GetSettingsAsync(ct);
        var before = PrivacySettingsResponse.From(settings);
        var updated = settings.Update(
            cmd.RequestDeadlineDays,
            cmd.ReturnRetentionYears,
            cmd.ArchivedClientReviewYears ?? settings.ArchivedClientReviewYears,
            time.GetUtcNow().UtcDateTime
        );
        if (updated.IsFailure)
            return Result.Failure<PrivacySettingsResponse>(updated.Error);

        var after = PrivacySettingsResponse.From(settings);
        var record = CustomerOperatorAudit.BuildPrivacySettingsChange(cmd.Operator, before, after);
        if (record.IsFailure)
            return Result.Failure<PrivacySettingsResponse>(record.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await CustomerOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(after);
    }
}
