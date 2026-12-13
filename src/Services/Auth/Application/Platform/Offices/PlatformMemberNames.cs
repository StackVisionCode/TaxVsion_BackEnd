using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Offices;

/// <summary>Quién es un id de personal: nombre y puesto, sin correo.</summary>
public sealed record PlatformMemberNameResponse(
    Guid UserId,
    Guid TenantId,
    string Name,
    string ActorType,
    bool IsOwner,
    string Status
);

public sealed record GetMemberNamesQuery(IReadOnlyList<Guid> UserIds, PlatformOperatorStamp? Operator = null);

/// <summary>
/// Nombres para listas de la consola que solo traen ids (p. ej. cuentas conectadas). Un id que no es de personal se
/// omite. Lectura sensible: una sola línea de auditoría por consulta.
/// </summary>
public static class GetMemberNamesHandler
{
    public const string ReadAction = "tenant.members.names_read";
    public const int MaxIds = 100;

    public static readonly Error TooMany = new("PlatformMembers.TooMany", "Ask for between 1 and 100 people.");

    public static async Task<Result<IReadOnlyList<PlatformMemberNameResponse>>> Handle(
        GetMemberNamesQuery query,
        IPlatformOfficeMembersReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var ids = query.UserIds.Distinct().ToList();
        if (ids.Count is 0 or > MaxIds)
            return Result.Failure<IReadOnlyList<PlatformMemberNameResponse>>(TooMany);

        var members = (await reader.FindStaffAsync(ids, ct))
            .Select(user => new PlatformMemberNameResponse(
                user.Id,
                user.TenantId,
                $"{user.Name} {user.LastName}".Trim(),
                user.ActorType.ToString(),
                user.IsOwner,
                user.Status.ToString()
            ))
            .ToList();

        var audit = await PlatformOffice.RecordSensitiveReadAsync(
            query.Operator,
            new PlatformOperatorAction(ReadAction, "TenantMembers", "names")
            {
                After = new { rowCount = members.Count },
            },
            unitOfWork,
            bus,
            ct
        );
        return audit.IsFailure
            ? Result.Failure<IReadOnlyList<PlatformMemberNameResponse>>(audit.Error)
            : Result.Success<IReadOnlyList<PlatformMemberNameResponse>>(members);
    }
}
