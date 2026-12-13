using BuildingBlocks.Results;
using TaxVision.Tasks.Application.ClientRequests.Abstractions;
using TaxVision.Tasks.Application.Tasks.Abstractions;

namespace TaxVision.Tasks.Application.ClientRequests.Queries;

/// <summary>
/// Todo lo que la firma le pidió a un cliente, para la vista del preparador en el perfil del
/// cliente. El portal ve lo suyo por <see cref="ListPortalClientRequestsQuery"/> (deriva el
/// cliente del token); esta consulta es la contraparte de staff, que pide el cliente explícito.
/// </summary>
/// <param name="ActorUserId">SP-02: sin <c>CanViewAll</c>, solo si el cliente está asignado a este usuario.</param>
public sealed record ListCustomerClientRequestsQuery(
    Guid TenantId,
    Guid CustomerId,
    bool OnlyOpen,
    Guid ActorUserId = default,
    bool CanViewAll = false
);

public static class ListCustomerClientRequestsHandler
{
    public static async Task<Result<IReadOnlyList<ClientRequestResponse>>> Handle(
        ListCustomerClientRequestsQuery query,
        IClientRequestRepository requests,
        ITaskCustomerAccess customers,
        CancellationToken ct
    )
    {
        // Cliente no asignado: lista vacía, sin confirmar que existe (mismo criterio que el correo).
        if (!await customers.CanLinkAsync(query.TenantId, query.ActorUserId, query.CanViewAll, query.CustomerId, ct))
            return Result.Success<IReadOnlyList<ClientRequestResponse>>([]);

        var found = await requests.ListForCustomerAsync(query.TenantId, query.CustomerId, query.OnlyOpen, ct);

        return Result.Success<IReadOnlyList<ClientRequestResponse>>([.. found.Select(ClientRequestResponse.From)]);
    }
}
