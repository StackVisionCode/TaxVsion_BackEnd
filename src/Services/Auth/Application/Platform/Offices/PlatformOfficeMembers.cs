using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Offices;

/// <summary>Un miembro del personal como metadato: correo enmascarado y sin IP.</summary>
public sealed record PlatformTenantMemberResponse(
    Guid UserId,
    string Name,
    string MaskedEmail,
    string ActorType,
    string Status,
    bool IsOwner,
    bool MfaEnabled,
    IReadOnlyList<string> Roles,
    DateTime JoinedAtUtc,
    DateTime? LastAccessAtUtc
);

public sealed record PlatformTenantMembersResponse(
    Guid TenantId,
    int ActiveCount,
    int InactiveCount,
    int PendingInvitationCount,
    bool Truncated,
    IReadOnlyList<PlatformTenantMemberResponse> Members
);

public sealed record PlatformTenantInvitationResponse(
    Guid InvitationId,
    string MaskedEmail,
    string ActorType,
    string Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    int ResendCount,
    DateTime? LastSentAtUtc
)
{
    public static PlatformTenantInvitationResponse From(Invitation invitation, DateTime now) =>
        new(
            invitation.Id,
            PlatformOffice.MaskEmail(invitation.Email),
            invitation.ActorType.ToString(),
            // Pendiente pero vencida se muestra como vencida.
            invitation.Status == InvitationStatus.Pending
            && invitation.ExpiresAtUtc <= now
                ? InvitationStatus.Expired.ToString()
                : invitation.Status.ToString(),
            invitation.CreatedAtUtc,
            invitation.ExpiresAtUtc,
            invitation.ResendCount,
            invitation.LastSentAtUtc
        );
}

public sealed record ListTenantMembersQuery(Guid TenantId, PlatformOperatorStamp? Operator = null);

public sealed record ListTenantInvitationsQuery(
    Guid TenantId,
    InvitationStatus? Status = null,
    int Page = 1,
    int Size = 50,
    PlatformOperatorStamp? Operator = null
);

/// <summary>V2-F5-L05: personal de una oficina cliente (sin clientes de portal). Lectura sensible auditada.</summary>
public static class ListTenantMembersHandler
{
    public const string ListedAction = "tenant.members.listed";
    public const int MaxMembers = 500;

    public static async Task<Result<PlatformTenantMembersResponse>> Handle(
        ListTenantMembersQuery query,
        ITenantRegistry tenants,
        IPlatformOfficeMembersReader reader,
        IInvitationRepository invitations,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var office = await PlatformOffice.RequireCustomerAsync(tenants, query.TenantId, ct);
        if (office.IsFailure)
            return Result.Failure<PlatformTenantMembersResponse>(office.Error);

        var rows = await reader.ListStaffAsync(query.TenantId, MaxMembers + 1, ct);
        var members = rows.Take(MaxMembers)
            .Select(row => new PlatformTenantMemberResponse(
                row.User.Id,
                $"{row.User.Name} {row.User.LastName}".Trim(),
                PlatformOffice.MaskEmail(row.User.Email),
                row.User.ActorType.ToString(),
                row.User.Status.ToString(),
                row.User.IsOwner,
                row.User.MfaEnabled,
                row.Roles,
                row.User.CreatedAtUtc,
                row.LastAccessAtUtc
            ))
            .ToList();
        var active = members.Count(member => member.Status == UserStatus.Active.ToString());
        var pending = await invitations.CountPendingAsync(query.TenantId, ct);

        var audit = await PlatformOffice.RecordSensitiveReadAsync(
            query.Operator,
            new PlatformOperatorAction(ListedAction, "TenantMembers", query.TenantId.ToString())
            {
                TargetTenantId = query.TenantId,
                After = new { rowCount = members.Count },
            },
            unitOfWork,
            bus,
            ct
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformTenantMembersResponse>(audit.Error);

        return Result.Success(
            new PlatformTenantMembersResponse(
                query.TenantId,
                active,
                members.Count - active,
                pending,
                rows.Count > MaxMembers,
                members
            )
        );
    }
}

/// <summary>V2-F5-L05: invitaciones de personal de una oficina cliente. Lectura sensible auditada.</summary>
public static class ListTenantInvitationsHandler
{
    public const string ListedAction = "tenant.invitations.listed";

    public static async Task<Result<PagedResult<PlatformTenantInvitationResponse>>> Handle(
        ListTenantInvitationsQuery query,
        ITenantRegistry tenants,
        IPlatformOfficeMembersReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.Size is < 1 or > 100)
            return Result.Failure<PagedResult<PlatformTenantInvitationResponse>>(
                new Error("Query.Pagination", "Page must be >= 1 and size between 1 and 100.")
            );

        var office = await PlatformOffice.RequireCustomerAsync(tenants, query.TenantId, ct);
        if (office.IsFailure)
            return Result.Failure<PagedResult<PlatformTenantInvitationResponse>>(office.Error);

        var page = await reader.ListStaffInvitationsAsync(query.TenantId, query.Status, query.Page, query.Size, ct);
        var now = DateTime.UtcNow;
        var items = page.Items.Select(invitation => PlatformTenantInvitationResponse.From(invitation, now)).ToList();

        var audit = await PlatformOffice.RecordSensitiveReadAsync(
            query.Operator,
            new PlatformOperatorAction(ListedAction, "TenantInvitations", query.TenantId.ToString())
            {
                TargetTenantId = query.TenantId,
                After = new { rowCount = items.Count, status = query.Status?.ToString() },
            },
            unitOfWork,
            bus,
            ct
        );
        if (audit.IsFailure)
            return Result.Failure<PagedResult<PlatformTenantInvitationResponse>>(audit.Error);

        return Result.Success(
            new PagedResult<PlatformTenantInvitationResponse>(items, page.Page, page.Size, page.TotalCount)
        );
    }
}
