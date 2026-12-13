using System.Text;
using System.Text.RegularExpressions;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Application.Terms.Versions.Commands;
using TaxVision.Auth.Domain.Terms;
using Wolverine;

namespace TaxVision.Auth.Application.Terms.Legal;

// Lecturas del Legal Center (F9).

public sealed record ListLegalVersionsQuery(TermsKind? Kind = null, string? Locale = null);

public sealed record LegalVersionItem(
    Guid Id,
    TermsKind Kind,
    string Version,
    string Locale,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveUntilUtc,
    string? ContentUri,
    string? ContentHash,
    string? PublishedReason,
    bool RequiresReacceptance,
    bool HasSource,
    bool IsCurrent,
    int AcceptedOffices,
    Guid PublishedByUserId,
    // F0-18: personas que aceptaron un texto personal o del portal.
    int AcceptedPeople = 0
);

/// <summary>Historial con la versión vigente marcada y cuántas oficinas aceptaron cada una (solo conteos).</summary>
public sealed record LegalVersionsResponse(IReadOnlyList<LegalVersionItem> Versions, int ActiveOffices);

public static class ListLegalVersionsHandler
{
    public static async Task<LegalVersionsResponse> Handle(
        ListLegalVersionsQuery query,
        ILegalCenterQueries queries,
        IUserTermsAcceptanceRepository people,
        CancellationToken ct
    )
    {
        var versions = await queries.ListVersionsAsync(query.Kind, query.Locale, ct);
        var versionIds = versions.Select(v => v.Id).ToList();
        var accepted = await queries.AcceptedOfficeCountsAsync(versionIds, ct);
        var acceptedPeople = await people.CountByVersionAsync(versionIds, ct);
        var activeOffices = await queries.ActiveCustomerOfficeCountAsync(ct);

        // Vigente = la más reciente ya en efecto y sin vencer, por documento e idioma.
        var now = DateTime.UtcNow;
        var current = versions
            .Where(v => v.EffectiveFromUtc <= now && (v.EffectiveUntilUtc is null || v.EffectiveUntilUtc > now))
            .GroupBy(v => (v.Kind, v.Locale))
            .Select(group => group.MaxBy(v => v.EffectiveFromUtc)!.Id)
            .ToHashSet();

        return new LegalVersionsResponse(
            versions
                .Select(v => new LegalVersionItem(
                    v.Id,
                    v.Kind,
                    v.Version,
                    v.Locale,
                    v.EffectiveFromUtc,
                    v.EffectiveUntilUtc,
                    v.ContentUri,
                    v.ContentHash,
                    v.PublishedReason,
                    v.RequiresReacceptance,
                    v.SourceMarkdown is not null,
                    current.Contains(v.Id),
                    accepted.GetValueOrDefault(v.Id),
                    v.CreatedByUserId,
                    acceptedPeople.GetValueOrDefault(v.Id)
                ))
                .ToList(),
            activeOffices
        );
    }
}

public sealed record GetLegalVersionSourceQuery(Guid VersionId);

/// <summary>Markdown con el que se publicó una versión (null si se subió como HTML).</summary>
public sealed record LegalVersionSource(Guid Id, TermsKind Kind, string Version, string Locale, string? Markdown);

public static class GetLegalVersionSourceHandler
{
    public static async Task<Result<LegalVersionSource>> Handle(
        GetLegalVersionSourceQuery query,
        ITermsVersionRepository versions,
        CancellationToken ct
    )
    {
        var version = await versions.GetByIdAsync(query.VersionId, ct);
        return version is null
            ? Result.Failure<LegalVersionSource>(LegalErrors.VersionNotFound)
            : Result.Success(
                new LegalVersionSource(
                    version.Id,
                    version.Kind,
                    version.Version,
                    version.Locale,
                    version.SourceMarkdown
                )
            );
    }
}

// Borradores.

public sealed record TermsDraftSummary(
    Guid Id,
    TermsKind Kind,
    string Version,
    string Locale,
    Guid? BasedOnVersionId,
    int Revision,
    DateTime UpdatedAtUtc,
    Guid UpdatedByUserId
);

public sealed record TermsDraftResponse(
    Guid Id,
    TermsKind Kind,
    string Version,
    string Locale,
    string Markdown,
    Guid? BasedOnVersionId,
    int Revision,
    DateTime CreatedAtUtc,
    Guid CreatedByUserId,
    DateTime UpdatedAtUtc,
    Guid UpdatedByUserId
)
{
    public static TermsDraftResponse From(TermsDraft draft) =>
        new(
            draft.Id,
            draft.Kind,
            draft.Version,
            draft.Locale,
            draft.Markdown,
            draft.BasedOnVersionId,
            draft.Revision,
            draft.CreatedAtUtc,
            draft.CreatedByUserId,
            draft.UpdatedAtUtc,
            draft.UpdatedByUserId
        );
}

public sealed record ListTermsDraftsQuery;

public static class ListTermsDraftsHandler
{
    public static async Task<IReadOnlyList<TermsDraftSummary>> Handle(
        ListTermsDraftsQuery query,
        ITermsDraftRepository drafts,
        CancellationToken ct
    ) =>
        (await drafts.ListAsync(ct))
            .OrderByDescending(d => d.UpdatedAtUtc)
            .Select(d => new TermsDraftSummary(
                d.Id,
                d.Kind,
                d.Version,
                d.Locale,
                d.BasedOnVersionId,
                d.Revision,
                d.UpdatedAtUtc,
                d.UpdatedByUserId
            ))
            .ToList();
}

public sealed record GetTermsDraftQuery(Guid DraftId);

public static class GetTermsDraftHandler
{
    public static async Task<Result<TermsDraftResponse>> Handle(
        GetTermsDraftQuery query,
        ITermsDraftRepository drafts,
        CancellationToken ct
    )
    {
        var draft = await drafts.GetByIdAsync(query.DraftId, ct);
        return draft is null
            ? Result.Failure<TermsDraftResponse>(LegalErrors.DraftNotFound)
            : Result.Success(TermsDraftResponse.From(draft));
    }
}

/// <summary>Nuevo borrador; si copia una versión, toma su documento, tipo e idioma.</summary>
public sealed record CreateTermsDraftCommand(
    TermsKind Kind,
    string Version,
    string Locale,
    Guid? CopyFromVersionId,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class CreateTermsDraftHandler
{
    public static async Task<Result<TermsDraftResponse>> Handle(
        CreateTermsDraftCommand command,
        ITermsDraftRepository drafts,
        ITermsVersionRepository versions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var kind = command.Kind;
        var locale = command.Locale;
        var markdown = string.Empty;
        if (command.CopyFromVersionId is { } sourceId)
        {
            var source = await versions.GetByIdAsync(sourceId, ct);
            if (source is null)
                return Result.Failure<TermsDraftResponse>(LegalErrors.VersionNotFound);
            kind = source.Kind;
            locale = source.Locale;
            markdown = source.SourceMarkdown ?? string.Empty;
        }

        var created = TermsDraft.Create(
            kind,
            command.Version,
            locale,
            markdown,
            command.CopyFromVersionId,
            command.OperatorUserId,
            DateTime.UtcNow
        );
        if (created.IsFailure)
            return Result.Failure<TermsDraftResponse>(created.Error);

        var audit = DraftAudit.Build(command.Operator, AuthOperatorAudit.TermsDraftCreated, created.Value);
        if (audit.IsFailure)
            return Result.Failure<TermsDraftResponse>(audit.Error);

        await drafts.AddAsync(created.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(TermsDraftResponse.From(created.Value));
    }
}

public sealed record EditTermsDraftCommand(
    Guid DraftId,
    string Version,
    string Markdown,
    int ExpectedRevision,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class EditTermsDraftHandler
{
    public static async Task<Result<TermsDraftResponse>> Handle(
        EditTermsDraftCommand command,
        ITermsDraftRepository drafts,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var draft = await drafts.GetByIdAsync(command.DraftId, ct);
        if (draft is null)
            return Result.Failure<TermsDraftResponse>(LegalErrors.DraftNotFound);

        var edited = draft.Edit(
            command.Version,
            command.Markdown,
            command.ExpectedRevision,
            command.OperatorUserId,
            DateTime.UtcNow
        );
        if (edited.IsFailure)
            return Result.Failure<TermsDraftResponse>(edited.Error);

        var audit = DraftAudit.Build(command.Operator, AuthOperatorAudit.TermsDraftEdited, draft);
        if (audit.IsFailure)
            return Result.Failure<TermsDraftResponse>(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(TermsDraftResponse.From(draft));
    }
}

public sealed record DiscardTermsDraftCommand(Guid DraftId, PlatformOperatorStamp? Operator = null);

public static class DiscardTermsDraftHandler
{
    public static async Task<Result> Handle(
        DiscardTermsDraftCommand command,
        ITermsDraftRepository drafts,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var draft = await drafts.GetByIdAsync(command.DraftId, ct);
        if (draft is null)
            return Result.Failure(LegalErrors.DraftNotFound);

        var audit = DraftAudit.Build(command.Operator, AuthOperatorAudit.TermsDraftDiscarded, draft);
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        drafts.Remove(draft);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}

/// <summary>Auditoría de operador de los borradores: tipo, idioma, versión y revisión, sin el texto.</summary>
internal static class DraftAudit
{
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        TermsDraft draft
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(action, nameof(TermsDraft), draft.Id.ToString())
            {
                After = new
                {
                    kind = draft.Kind.ToString(),
                    locale = draft.Locale,
                    version = draft.Version,
                    revision = draft.Revision,
                },
            }
        );
}

/// <summary>
/// Publica un borrador: arma el HTML desde el Markdown, crea la versión inmutable con motivo y reaceptación, y quita
/// el borrador en el mismo guardado. El flujo de subida, auditoría y catálogo es el de <see cref="PublishTermsVersionHandler"/>.
/// </summary>
public sealed record PublishTermsDraftCommand(
    Guid DraftId,
    int ExpectedRevision,
    string Reason,
    bool RequiresReacceptance,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

public static partial class PublishTermsDraftHandler
{
    public static async Task<Result<TermsVersionResponse>> Handle(
        PublishTermsDraftCommand command,
        ITermsDraftRepository drafts,
        ILegalCenterQueries queries,
        ITermsVersionRepository versions,
        ITermsContentStorageClient storageClient,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var draft = await drafts.GetByIdAsync(command.DraftId, ct);
        if (draft is null)
            return Result.Failure<TermsVersionResponse>(LegalErrors.DraftNotFound);
        if (draft.Revision != command.ExpectedRevision)
            return Result.Failure<TermsVersionResponse>(LegalErrors.DraftConflict);

        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<TermsVersionResponse>(LegalErrors.ReasonInvalid);
        if (string.IsNullOrWhiteSpace(draft.Markdown))
            return Result.Failure<TermsVersionResponse>(LegalErrors.DocumentEmpty);
        if (await queries.VersionExistsAsync(draft.Kind, draft.Locale, draft.Version, ct))
            return Result.Failure<TermsVersionResponse>(LegalErrors.VersionTaken);

        // Se quita antes del guardado del publicador: versión nueva y borrador van en la misma transacción.
        drafts.Remove(draft);

        var html = Encoding.UTF8.GetBytes(LegalMarkdown.ToHtml(draft.Markdown));
        var fileName =
            $"{draft.Kind}-{draft.Locale}-{UnsafeFileChars().Replace(draft.Version, "-")}.html".ToLowerInvariant();
        return await PublishTermsVersionHandler.Handle(
            new PublishTermsVersionCommand(
                draft.Kind,
                draft.Version,
                html,
                fileName,
                "text/html",
                draft.Locale,
                command.OperatorUserId,
                null,
                command.Operator,
                reason.Value.Value,
                command.RequiresReacceptance,
                draft.Markdown
            ),
            versions,
            storageClient,
            unitOfWork,
            bus,
            correlation,
            ct
        );
    }

    [GeneratedRegex("[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeFileChars();
}
