using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Terms;

/// <summary>
/// Borrador del Legal Center (D-10): Markdown restringido que se edita libremente hasta publicarlo. Al publicar se
/// convierte en una <see cref="TermsVersion"/> inmutable y el borrador desaparece. <see cref="Revision"/> evita que
/// dos operadores se pisen.
/// </summary>
public sealed class TermsDraft : BaseEntity
{
    public const int MaxMarkdownLength = 200_000;

    /// <summary>Idiomas de los documentos: los de la plataforma (en, es). La aceptación se exige en en-US.</summary>
    public static readonly IReadOnlyList<string> SupportedLocales = ["en-US", "es-US"];

    private TermsDraft() { }

    public TermsKind Kind { get; private set; }
    public string Version { get; private set; } = default!;
    public string Locale { get; private set; } = default!;
    public string Markdown { get; private set; } = default!;

    /// <summary>Versión publicada de la que se copió, o null si empezó vacío.</summary>
    public Guid? BasedOnVersionId { get; private set; }

    public int Revision { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedByUserId { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedByUserId { get; private set; }

    public static Result<TermsDraft> Create(
        TermsKind kind,
        string version,
        string locale,
        string markdown,
        Guid? basedOnVersionId,
        Guid operatorUserId,
        DateTime nowUtc
    )
    {
        var invalid = Validate(version, locale, markdown);
        if (invalid is not null)
            return Result.Failure<TermsDraft>(invalid);

        return Result.Success(
            new TermsDraft
            {
                Kind = kind,
                Version = version.Trim(),
                Locale = locale,
                Markdown = markdown,
                BasedOnVersionId = basedOnVersionId,
                Revision = 1,
                CreatedAtUtc = nowUtc,
                CreatedByUserId = operatorUserId,
                UpdatedAtUtc = nowUtc,
                UpdatedByUserId = operatorUserId,
            }
        );
    }

    /// <summary>Cambia el texto y la etiqueta de versión si nadie lo cambió desde <paramref name="expectedRevision"/>.</summary>
    public Result Edit(string version, string markdown, int expectedRevision, Guid operatorUserId, DateTime nowUtc)
    {
        if (expectedRevision != Revision)
            return Result.Failure(LegalErrors.DraftConflict);

        var invalid = Validate(version, Locale, markdown);
        if (invalid is not null)
            return Result.Failure(invalid);

        Version = version.Trim();
        Markdown = markdown;
        Revision++;
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = operatorUserId;
        return Result.Success();
    }

    private static Error? Validate(string version, string locale, string markdown)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Trim().Length > 64)
            return LegalErrors.VersionInvalid;
        if (!SupportedLocales.Contains(locale, StringComparer.Ordinal))
            return LegalErrors.LocaleInvalid;
        if (markdown is null || markdown.Length > MaxMarkdownLength)
            return LegalErrors.DocumentTooLong;
        return null;
    }
}

public static class LegalErrors
{
    public static readonly Error DraftConflict = new(
        "Legal.DraftConflict",
        "Someone else changed this draft. Reload it to see their changes."
    );
    public static readonly Error VersionInvalid = new("Legal.VersionInvalid", "Version must be 1 to 64 characters.");
    public static readonly Error LocaleInvalid = new(
        "Legal.LocaleInvalid",
        "Choose English (en-US) or Spanish (es-US)."
    );
    public static readonly Error DocumentTooLong = new(
        "Legal.DocumentTooLong",
        "The document can have at most 200,000 characters."
    );
    public static readonly Error DocumentEmpty = new("Legal.DocumentEmpty", "Write the document before publishing it.");
    public static readonly Error DraftNotFound = new("Legal.DraftNotFound", "The draft doesn't exist.");
    public static readonly Error VersionNotFound = new("Legal.VersionNotFound", "The version doesn't exist.");
    public static readonly Error VersionTaken = new(
        "Legal.VersionTaken",
        "That version already exists for this document and language."
    );
    public static readonly Error ReasonInvalid = new(
        "Platform.ReasonInvalid",
        "Write a reason of 10 to 500 characters."
    );
}
