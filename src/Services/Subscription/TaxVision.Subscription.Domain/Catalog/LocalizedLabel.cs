using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Catalog;

/// <summary>
/// Nombre y descripción visibles de un plan, módulo o add-on en inglés y en español (COM-017). Los dos idiomas son
/// obligatorios, con largo acotado y sin marcado: el landing y el CRM los pintan tal cual.
/// </summary>
public sealed record LocalizedLabel
{
    public const int MaxNameLength = 120;
    public const int MaxDescriptionLength = 500;

    public string EnName { get; private init; } = default!;
    public string EnDescription { get; private init; } = default!;
    public string EsName { get; private init; } = default!;
    public string EsDescription { get; private init; } = default!;

    private LocalizedLabel() { }

    public static Result<LocalizedLabel> Create(
        string? enName,
        string? enDescription,
        string? esName,
        string? esDescription
    )
    {
        var checks = new[]
        {
            Check("en.name", enName, MaxNameLength),
            Check("en.description", enDescription, MaxDescriptionLength),
            Check("es.name", esName, MaxNameLength),
            Check("es.description", esDescription, MaxDescriptionLength),
        };
        foreach (var check in checks)
            if (check.IsFailure)
                return Result.Failure<LocalizedLabel>(check.Error);

        return Result.Success(
            new LocalizedLabel
            {
                EnName = enName!.Trim(),
                EnDescription = enDescription!.Trim(),
                EsName = esName!.Trim(),
                EsDescription = esDescription!.Trim(),
            }
        );
    }

    private static Result Check(string field, string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Result.Failure(
                new Error("Catalog.LabelRequired", "Both languages need a name and a description.").WithParams(
                    ("field", field)
                )
            );
        if (text.Trim().Length > maxLength)
            return Result.Failure(
                new Error("Catalog.LabelTooLong", "A label is too long.").WithParams(
                    ("field", field),
                    ("max", maxLength)
                )
            );
        // Sin marcado: se pinta como texto en dos frontends.
        if (text.IndexOfAny(['<', '>']) >= 0)
            return Result.Failure(
                new Error("Catalog.LabelHasMarkup", "A label cannot contain markup.").WithParams(("field", field))
            );
        return Result.Success();
    }
}
