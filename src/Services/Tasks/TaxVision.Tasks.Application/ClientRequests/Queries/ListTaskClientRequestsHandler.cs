using BuildingBlocks.Results;
using TaxVision.Tasks.Application.ClientRequests.Abstractions;
using TaxVision.Tasks.Application.Tasks.Abstractions;
using TaxVision.Tasks.Domain.ClientRequests;

namespace TaxVision.Tasks.Application.ClientRequests.Queries;

/// <summary>Lo que la firma le pidió al cliente por este encargo, para la vista del preparador.</summary>
/// <param name="ActorUserId">SP-02: sin <c>CanViewAll</c>, solo lo de clientes asignados a este usuario.</param>
public sealed record ListTaskClientRequestsQuery(
    Guid TenantId,
    Guid TaskId,
    Guid ActorUserId = default,
    bool CanViewAll = false
);

public static class ListTaskClientRequestsHandler
{
    public static async Task<Result<IReadOnlyList<ClientRequestResponse>>> Handle(
        ListTaskClientRequestsQuery query,
        IClientRequestRepository requests,
        ITaskCustomerAccess customers,
        CancellationToken ct
    )
    {
        var found = await requests.ListForTaskAsync(query.TenantId, query.TaskId, ct);
        var visible = await VisibleCustomersAsync(query, found, customers, ct);

        return Result.Success<IReadOnlyList<ClientRequestResponse>>([
            .. found.Where(r => visible.Contains(r.CustomerId)).Select(ClientRequestResponse.From),
        ]);
    }

    private static async Task<HashSet<Guid>> VisibleCustomersAsync(
        ListTaskClientRequestsQuery query,
        IReadOnlyList<ClientRequest> found,
        ITaskCustomerAccess customers,
        CancellationToken ct
    )
    {
        var visible = new HashSet<Guid>();
        foreach (var customerId in found.Select(r => r.CustomerId).Distinct())
            if (await customers.CanLinkAsync(query.TenantId, query.ActorUserId, query.CanViewAll, customerId, ct))
                visible.Add(customerId);
        return visible;
    }
}
