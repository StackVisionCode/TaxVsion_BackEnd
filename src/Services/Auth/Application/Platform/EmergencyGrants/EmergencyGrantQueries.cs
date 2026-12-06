using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.EmergencyGrants;

public sealed record ListEmergencyGrantsQuery(EmergencyAccessGrantStatus? Status = null);

public sealed record GetEmergencyGrantQuery(Guid GrantId);

public static class ListEmergencyGrantsHandler
{
    public static async Task<IReadOnlyList<EmergencyGrantResponse>> Handle(
        ListEmergencyGrantsQuery query,
        IEmergencyAccessGrantRepository grants,
        CancellationToken ct
    ) => (await grants.ListAsync(query.Status, ct)).Select(EmergencyGrantResponse.From).ToList();
}

public static class GetEmergencyGrantHandler
{
    public static async Task<Result<EmergencyGrantResponse>> Handle(
        GetEmergencyGrantQuery query,
        IEmergencyAccessGrantRepository grants,
        CancellationToken ct
    ) =>
        await grants.GetAsync(query.GrantId, ct) is { } grant
            ? Result.Success(EmergencyGrantResponse.From(grant))
            : Result.Failure<EmergencyGrantResponse>(EmergencyGrantErrors.NotFound);
}
