using System.Reflection;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Pedidos de exportación en memoria; asigna el consecutivo como la base.</summary>
internal sealed class InMemoryOfficeExportRepository(IReadOnlyCollection<User>? users = null) : IOfficeExportRepository
{
    private static readonly PropertyInfo Sequence = typeof(OfficeExportRequest).GetProperty(
        nameof(OfficeExportRequest.Sequence)
    )!;

    public List<OfficeExportRequest> Requests { get; } = [];
    public OfficeExportPolicy? Policy { get; set; }

    public Task<OfficeExportRequest?> GetAsync(Guid requestId, CancellationToken ct) =>
        Task.FromResult(Requests.FirstOrDefault(request => request.Id == requestId));

    public Task<OfficeExportRequest?> GetLatestAsync(Guid officeTenantId, CancellationToken ct) =>
        Task.FromResult(Requests.LastOrDefault(request => request.OfficeTenantId == officeTenantId));

    public Task<OfficeExportRequest?> GetPendingAsync(Guid officeTenantId, CancellationToken ct) =>
        Task.FromResult(
            Requests.FirstOrDefault(request => request.OfficeTenantId == officeTenantId && request.IsPending)
        );

    public Task<IReadOnlyList<OfficeExportRequest>> ListAsync(
        OfficeExportRequestStatus? status,
        Guid? officeTenantId,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<OfficeExportRequest>>([
            .. Requests
                .Where(request => status is null || request.Status == status)
                .Where(request => officeTenantId is null || request.OfficeTenantId == officeTenantId)
                .Take(take),
        ]);

    public Task<IReadOnlyList<Guid>> GetDueReminderIdsAsync(
        DateTime alertedBeforeUtc,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<Guid>>([
            .. Requests
                .Where(request => request.IsPending && request.LastAlertAtUtc <= alertedBeforeUtc)
                .Select(request => request.Id),
        ]);

    public Task AddAsync(OfficeExportRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        Sequence.SetValue(request, Requests.Count);
        return Task.CompletedTask;
    }

    public Task<OfficeExportPolicy?> GetPolicyAsync(CancellationToken ct) => Task.FromResult(Policy);

    public Task AddPolicyAsync(OfficeExportPolicy policy, CancellationToken ct)
    {
        Policy = policy;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<Guid, User>> GetUsersAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyDictionary<Guid, User>>(
            (users ?? []).Where(user => userIds.Contains(user.Id)).ToDictionary(user => user.Id)
        );
}
