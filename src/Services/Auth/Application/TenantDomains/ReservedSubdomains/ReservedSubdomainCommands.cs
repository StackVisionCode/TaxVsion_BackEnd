using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.TenantDomains;
using Wolverine;

namespace TaxVision.Auth.Application.TenantDomains.ReservedSubdomains;

public sealed record ReservedSubdomainItem(
    Guid Id,
    string Slug,
    string Reason,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc
);

public sealed record ReservedSubdomainsResponse(int BaseCount, IReadOnlyList<ReservedSubdomainItem> Extra);

/// <summary>Resultado de probar un nombre: Source es "base", "extra" o null (libre de reservas).</summary>
public sealed record ReservedSubdomainCheckResponse(
    string Slug,
    bool Reserved,
    string? Source,
    string? FormatError,
    ReservedSubdomainMatchView? Match = null
);

/// <summary>Motivo del bloqueo. Rule: Exact, State, Prefix, Suffix, Token, Brand o Extra; Note es el motivo del nombre extra.</summary>
public sealed record ReservedSubdomainMatchView(string Rule, string? Category, string Term, string? Note);

/// <summary>La lista base por categoría y sus reglas, para mostrarla en la consola.</summary>
public sealed record BuiltInReservedSubdomainsResponse(
    IReadOnlyList<ReservedSubdomainCategory> Categories,
    ReservedSubdomainRules Rules
);

public static class BuiltInReservedSubdomains
{
    public const string RuleExtra = "Extra";

    public static BuiltInReservedSubdomainsResponse Build() =>
        new(ReservedSubdomainNames.Categories, ReservedSubdomainNames.Rules);
}

public sealed record AddedReservedSubdomainResponse(ReservedSubdomainItem Entry, bool UsedByOffice);

public sealed record ListReservedSubdomainsQuery;

public sealed record CheckReservedSubdomainQuery(string? Slug);

public sealed record AddReservedSubdomainCommand(
    Guid RequestedByUserId,
    string? Slug,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RemoveReservedSubdomainCommand(
    Guid EntryId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class ReservedSubdomainErrors
{
    public static readonly Error NotFound = new("ReservedSubdomain.NotFound", "The reserved subdomain was not found.");

    public static readonly Error AlreadyInBase = new(
        "ReservedSubdomain.AlreadyInBase",
        "This subdomain is already covered by the built-in reserved list."
    );

    public static readonly Error Duplicate = new(
        "ReservedSubdomain.Duplicate",
        "This subdomain is already in the extra reserved list."
    );
}

public static class ReservedSubdomainAudit
{
    public const string Resource = "ReservedSubdomain";
    public const string Added = "reserved_subdomain.added";
    public const string Removed = "reserved_subdomain.removed";
}

internal static class ReservedSubdomainMapping
{
    internal static ReservedSubdomainItem ToItem(ReservedSubdomainEntry entry) =>
        new(entry.Id, entry.Slug, entry.Reason, entry.CreatedByUserId, entry.CreatedAtUtc);
}

public static class ListReservedSubdomainsHandler
{
    public static async Task<ReservedSubdomainsResponse> Handle(
        ListReservedSubdomainsQuery query,
        IReservedSubdomainEntryRepository reservedNames,
        CancellationToken ct
    ) =>
        new(
            ReservedSubdomainNames.BaseCount,
            (await reservedNames.ListAsync(ct)).Select(ReservedSubdomainMapping.ToItem).ToList()
        );
}

public static class CheckReservedSubdomainHandler
{
    public static async Task<ReservedSubdomainCheckResponse> Handle(
        CheckReservedSubdomainQuery query,
        IReservedSubdomainEntryRepository reservedNames,
        CancellationToken ct
    )
    {
        var normalized = query.Slug?.Trim().ToLowerInvariant() ?? string.Empty;
        var slug = SubdomainSlug.Create(normalized);
        if (slug.IsFailure && slug.Error.Code != SubdomainSlug.Reserved.Code)
            return new ReservedSubdomainCheckResponse(normalized, false, null, slug.Error.Code);

        if (slug.IsFailure)
        {
            var match = ReservedSubdomainNames.Explain(normalized);
            return new ReservedSubdomainCheckResponse(
                normalized,
                true,
                "base",
                null,
                match is null ? null : new ReservedSubdomainMatchView(match.Rule, match.Category, match.Term, null)
            );
        }

        var skeleton = ReservedSubdomainNames.Skeleton(normalized);
        var extra = (await reservedNames.ListAsync(ct)).FirstOrDefault(entry => entry.Skeleton == skeleton);
        return extra is null
            ? new ReservedSubdomainCheckResponse(normalized, false, null, null)
            : new ReservedSubdomainCheckResponse(
                normalized,
                true,
                "extra",
                null,
                new ReservedSubdomainMatchView(BuiltInReservedSubdomains.RuleExtra, null, extra.Slug, extra.Reason)
            );
    }
}

/// <summary>Agrega un nombre a la lista extra. Si una oficina ya lo usa, se guarda igual y se avisa (no se renombra).</summary>
public static class AddReservedSubdomainHandler
{
    public static async Task<Result<AddedReservedSubdomainResponse>> Handle(
        AddReservedSubdomainCommand command,
        IReservedSubdomainEntryRepository reservedNames,
        ITenantDomainRepository domains,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var created = ReservedSubdomainEntry.Create(
            command.Slug,
            command.Reason,
            command.RequestedByUserId,
            DateTime.UtcNow
        );
        if (created.IsFailure)
            return Result.Failure<AddedReservedSubdomainResponse>(created.Error);
        var entry = created.Value;

        if (ReservedSubdomainNames.IsReserved(entry.Slug))
            return Result.Failure<AddedReservedSubdomainResponse>(ReservedSubdomainErrors.AlreadyInBase);
        if (await reservedNames.MatchesAsync(entry.Slug, ct))
            return Result.Failure<AddedReservedSubdomainResponse>(ReservedSubdomainErrors.Duplicate);

        var usedByOffice = await domains.SlugExistsAsync(entry.Slug, ct);
        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                ReservedSubdomainAudit.Added,
                ReservedSubdomainAudit.Resource,
                entry.Id.ToString()
            )
            {
                Reason = entry.Reason,
                After = new { slug = entry.Slug, usedByOffice },
            }
        );
        if (record.IsFailure)
            return Result.Failure<AddedReservedSubdomainResponse>(record.Error);

        await reservedNames.AddAsync(entry, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(new AddedReservedSubdomainResponse(ReservedSubdomainMapping.ToItem(entry), usedByOffice));
    }
}

public static class RemoveReservedSubdomainHandler
{
    public static async Task<Result> Handle(
        RemoveReservedSubdomainCommand command,
        IReservedSubdomainEntryRepository reservedNames,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        var entry = await reservedNames.GetByIdAsync(command.EntryId, ct);
        if (entry is null)
            return Result.Failure(ReservedSubdomainErrors.NotFound);

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                ReservedSubdomainAudit.Removed,
                ReservedSubdomainAudit.Resource,
                entry.Id.ToString()
            )
            {
                Reason = reason.Value.Value,
                Before = new { slug = entry.Slug, reason = entry.Reason },
            }
        );
        if (record.IsFailure)
            return Result.Failure(record.Error);

        reservedNames.Remove(entry);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success();
    }
}
