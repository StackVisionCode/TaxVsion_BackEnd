using System.Globalization;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>Movimiento sugerido por el modelo. Siempre queda sujeto a revisión del staff antes de usarse.</summary>
public sealed class FinancialMovement : AggregateRoot, ITenantOwned
{
    public const string Credit = "credit";
    public const string Debit = "debit";
    public const decimal MaxAmount = 1_000_000_000m;
    public const int MaxDescriptionLength = 500;
    public const int MaxCategoryLength = 120;
    public const int MinTransactionYear = 1900;

    private readonly List<FinancialMovementChange> _changes = [];

    private FinancialMovement() { }

    public Guid CustomerId { get; private set; }
    public Guid ImportDocumentId { get; private set; }
    public DateOnly TransactionDate { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string Direction { get; private set; } = string.Empty;
    public string SuggestedCategory { get; private set; } = string.Empty;
    public int SourcePage { get; private set; }
    public MovementReviewStatus ReviewStatus { get; private set; } = MovementReviewStatus.NeedsReview;

    /// <summary>Contrato anterior: verdadero solo mientras nadie lo revisó.</summary>
    public bool RequiresReview => ReviewStatus == MovementReviewStatus.NeedsReview;

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Token de concurrencia; sube en cada cambio y nunca retrocede.</summary>
    public long Version { get; private set; }

    /// <summary>Última corrección de lo extraído (texto, importe, dirección o fecha). Nulo si sigue como lo leyó la IA.</summary>
    public DateTime? LastEditedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? LastEditedBy { get; private set; }

    /// <summary>Cambios de esta operación. El historial completo se lee aparte: es solo de inserción.</summary>
    public IReadOnlyCollection<FinancialMovementChange> Changes => _changes;

    public static Result<FinancialMovement> Create(
        Guid tenantId,
        Guid customerId,
        Guid documentId,
        DateOnly date,
        string? description,
        decimal amount,
        string? currency,
        string? direction,
        string? suggestedCategory,
        int sourcePage
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.TenantRequired);
        if (customerId == Guid.Empty)
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.CustomerRequired);
        if (documentId == Guid.Empty)
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.DocumentRequired);
        if (amount <= 0 || amount > MaxAmount)
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.MovementInvalidAmount);
        if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.MovementInvalidCurrency);
        if (direction is not (Credit or Debit))
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.MovementInvalidDirection);
        if (string.IsNullOrWhiteSpace(description))
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.MovementDescriptionRequired);
        if (string.IsNullOrWhiteSpace(suggestedCategory))
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.MovementCategoryRequired);
        if (sourcePage < 1)
            return Result.Failure<FinancialMovement>(FinancialInsightsErrors.MovementInvalidSourcePage);

        var movement = new FinancialMovement
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            ImportDocumentId = documentId,
            TransactionDate = date,
            Description = Truncate(description, MaxDescriptionLength),
            Amount = amount,
            Currency = currency.ToUpperInvariant(),
            Direction = direction,
            // Catálogo cerrado: lo que la IA no clasifique dentro de él queda sin categoría.
            SuggestedCategory = MovementCategories.FromCatalog(suggestedCategory),
            SourcePage = sourcePage,
            CreatedAtUtc = DateTime.UtcNow,
        };
        movement.SetTenant(tenantId);
        return Result.Success(movement);
    }

    /// <summary>Corrige el movimiento; <c>false</c> si no cambia nada (no escribe ni sube versión).</summary>
    /// <param name="officeCategories">Categorías propias de la oficina que se pueden elegir, además del catálogo.</param>
    public Result<bool> Correct(
        MovementCorrection correction,
        long expectedVersion,
        Guid userId,
        DateTime nowUtc,
        IReadOnlyCollection<string>? officeCategories = null
    ) =>
        expectedVersion != Version
            ? Result.Failure<bool>(FinancialInsightsErrors.MovementVersionConflict)
            : Apply(correction, userId, nowUtc, officeCategories);

    /// <summary>Cambia solo el estado de revisión, sin versión esperada (marcar varios a la vez).</summary>
    public Result<bool> Review(MovementReviewStatus status, string? reason, Guid userId, DateTime nowUtc) =>
        Apply(new MovementCorrection(Status: status, Reason: reason), userId, nowUtc);

    private Result<bool> Apply(
        MovementCorrection correction,
        Guid userId,
        DateTime nowUtc,
        IReadOnlyCollection<string>? officeCategories = null
    )
    {
        if (userId == Guid.Empty)
            return Result.Failure<bool>(FinancialInsightsErrors.MovementEditorRequired);
        if (correction.Description is not null && string.IsNullOrWhiteSpace(correction.Description))
            return Result.Failure<bool>(FinancialInsightsErrors.MovementDescriptionRequired);
        if (correction.Category is not null && string.IsNullOrWhiteSpace(correction.Category))
            return Result.Failure<bool>(FinancialInsightsErrors.MovementCategoryRequired);
        string? chosen = null;
        if (correction.Category is not null && !MovementCategories.TryGet(correction.Category, out chosen))
        {
            // Fuera del catálogo solo vale una categoría propia de la oficina; se guarda con su marca.
            var own = officeCategories?.FirstOrDefault(name =>
                string.Equals(name, correction.Category.Trim(), StringComparison.OrdinalIgnoreCase)
            );
            if (own is null)
                return Result.Failure<bool>(FinancialInsightsErrors.MovementInvalidCategory);
            chosen = MovementCategories.Own(own);
        }
        if (correction.Amount is <= 0 or > MaxAmount)
            return Result.Failure<bool>(FinancialInsightsErrors.MovementInvalidAmount);
        if (correction.Direction is not (null or Credit or Debit))
            return Result.Failure<bool>(FinancialInsightsErrors.MovementInvalidDirection);
        if (correction.TransactionDate is { Year: < MinTransactionYear })
            return Result.Failure<bool>(FinancialInsightsErrors.MovementInvalidDate);
        if (correction.Status is { } requested && !Enum.IsDefined(requested))
            return Result.Failure<bool>(FinancialInsightsErrors.MovementInvalidStatus);

        var description = correction.Description is null
            ? Description
            : Truncate(correction.Description, MaxDescriptionLength);
        // Elegir la categoría con la que ya se lee un texto antiguo no es un cambio.
        var category =
            chosen is null || MovementCategories.Shown(chosen) == MovementCategories.Normalize(SuggestedCategory)
                ? SuggestedCategory
                : chosen;
        var amount = correction.Amount ?? Amount;
        var direction = correction.Direction ?? Direction;
        var date = correction.TransactionDate ?? TransactionDate;
        var edited =
            description != Description
            || category != SuggestedCategory
            || amount != Amount
            || direction != Direction
            || date != TransactionDate;
        // Corregir una fila pendiente la da por revisada, salvo que se elija otro estado.
        var status =
            correction.Status
            ?? (
                edited && ReviewStatus == MovementReviewStatus.NeedsReview
                    ? MovementReviewStatus.Reviewed
                    : ReviewStatus
            );

        var reason = string.IsNullOrWhiteSpace(correction.Reason)
            ? null
            : Truncate(correction.Reason, FinancialMovementChange.MaxReasonLength);
        var touchesTotals =
            correction.Amount is not null || correction.Direction is not null || correction.TransactionDate is not null;
        var excludes = status == MovementReviewStatus.Excluded && ReviewStatus != MovementReviewStatus.Excluded;
        if ((touchesTotals || excludes) && reason is null)
            return Result.Failure<bool>(FinancialInsightsErrors.MovementReasonRequired);

        if (!edited && status == ReviewStatus)
            return Result.Success(false);

        void Record(string field, string before, string after)
        {
            if (before != after)
                _changes.Add(FinancialMovementChange.Record(this, field, before, after, reason, userId, nowUtc));
        }

        Record(MovementFields.Description, Description, description);
        Record(
            MovementFields.Category,
            MovementCategories.Shown(SuggestedCategory),
            MovementCategories.Shown(category)
        );
        Record(MovementFields.Amount, Text(Amount), Text(amount));
        Record(MovementFields.Direction, Direction, direction);
        Record(MovementFields.TransactionDate, Text(TransactionDate), Text(date));
        Record(MovementFields.Status, ReviewStatus.ToString(), status.ToString());

        Description = description;
        SuggestedCategory = category;
        Amount = amount;
        Direction = direction;
        TransactionDate = date;
        ReviewStatus = status;
        Version++;
        if (edited)
        {
            LastEditedAtUtc = nowUtc;
            LastEditedBy = userId;
        }
        return Result.Success(true);
    }

    public new Result SetTenant(Guid tenantId)
    {
        var allowed = TenantGuard.CanAssign(TenantId, tenantId);
        if (allowed.IsSuccess)
            base.SetTenant(tenantId);
        return allowed;
    }

    void ITenantOwned.SetTenant(Guid tenantId) => SetTenant(tenantId);

    private static string Text(decimal amount) => amount.ToString("0.00##", CultureInfo.InvariantCulture);

    private static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Truncate(string value, int max)
    {
        var trimmed = value.Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }
}
