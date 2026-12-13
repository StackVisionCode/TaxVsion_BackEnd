using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Customer.Domain.Privacy;

/// <summary>
/// PB-14 (D-95): constancia de que una oficina ya recibió este mes la lista de clientes archivados sin actividad.
/// Una fila por oficina y mes (yyyyMM). Solo avisa: el administrador decide y borra con "Delete client".
/// </summary>
public sealed class ArchivedClientReview : TenantEntity
{
    private ArchivedClientReview() { }

    public int Period { get; private set; }
    public int StaleCount { get; private set; }
    public int InactiveYears { get; private set; }
    public DateTime CutoffUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Sin actividad desde antes de este instante.</summary>
    public static DateTime CutoffFor(DateTime nowUtc, int years) => nowUtc.AddYears(-years);

    public static int PeriodOf(DateTime nowUtc) => nowUtc.Year * 100 + nowUtc.Month;

    public static Result<ArchivedClientReview> Record(Guid tenantId, DateTime nowUtc, int inactiveYears, int staleCount)
    {
        if (tenantId == Guid.Empty || staleCount <= 0 || inactiveYears <= 0)
            return Result.Failure<ArchivedClientReview>(
                new Error("ArchivedClientReview.Empty", "There are no archived clients to review.")
            );

        var review = new ArchivedClientReview
        {
            Id = Guid.NewGuid(),
            Period = PeriodOf(nowUtc),
            StaleCount = staleCount,
            InactiveYears = inactiveYears,
            CutoffUtc = CutoffFor(nowUtc, inactiveYears),
            CreatedAtUtc = nowUtc,
        };
        review.SetTenant(tenantId);
        return Result.Success(review);
    }
}
