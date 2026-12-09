using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;

namespace TaxVision.FinancialInsights.Tests.Domain;

public sealed class FinancialMovementTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid Document = Guid.NewGuid();
    private static readonly DateOnly Date = new(2026, 1, 15);
    private static readonly Guid Editor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 8, 15, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, "USD", "debit", "Coffee", "Meals", 1, "Import.Movement.InvalidAmount")]
    [InlineData(1_000_000_001, "USD", "debit", "Coffee", "Meals", 1, "Import.Movement.InvalidAmount")]
    [InlineData(10, "US", "debit", "Coffee", "Meals", 1, "Import.Movement.InvalidCurrency")]
    [InlineData(10, "U5D", "debit", "Coffee", "Meals", 1, "Import.Movement.InvalidCurrency")]
    [InlineData(10, "USD", "refund", "Coffee", "Meals", 1, "Import.Movement.InvalidDirection")]
    [InlineData(10, "USD", "debit", " ", "Meals", 1, "Import.Movement.DescriptionRequired")]
    [InlineData(10, "USD", "debit", "Coffee", "", 1, "Import.Movement.CategoryRequired")]
    [InlineData(10, "USD", "debit", "Coffee", "Meals", 0, "Import.Movement.InvalidSourcePage")]
    public void Invalid_suggestions_are_failures_not_exceptions(
        double amount,
        string currency,
        string direction,
        string description,
        string category,
        int page,
        string code
    )
    {
        var result = FinancialMovement.Create(
            Tenant,
            Customer,
            Document,
            Date,
            description,
            (decimal)amount,
            currency,
            direction,
            category,
            page
        );

        Assert.Equal(code, result.Error.Code);
    }

    [Fact]
    public void Valid_suggestion_is_normalized_and_requires_review()
    {
        var movement = FinancialMovement
            .Create(Tenant, Customer, Document, Date, "  Coffee shop ", 12.5m, "usd", "debit", " Meals ", 2)
            .Value;

        Assert.Equal("USD", movement.Currency);
        Assert.Equal("Coffee shop", movement.Description);
        Assert.Equal("Meals", movement.SuggestedCategory);
        Assert.True(movement.RequiresReview);
        Assert.Equal(Tenant, movement.TenantId);
    }

    [Theory]
    [InlineData("Transfers", "Transfer")]
    [InlineData("food & drink", "Meals")]
    [InlineData("Something the model made up", "Uncategorized")]
    public void A_new_movement_always_carries_a_category_of_the_catalog(string suggested, string category)
    {
        var movement = FinancialMovement
            .Create(Tenant, Customer, Document, Date, "Coffee shop", 12.5m, "USD", "debit", suggested, 2)
            .Value;

        Assert.Equal(category, movement.SuggestedCategory);
    }

    [Fact]
    public void The_category_is_corrected_only_with_a_name_of_the_catalog()
    {
        var movement = Movement();

        var invented = movement.Correct(new MovementCorrection(Category: "Pets"), 0, Editor, Now);
        var alias = movement.Correct(new MovementCorrection(Category: "Transfers"), 0, Editor, Now);

        Assert.Equal("Import.Movement.InvalidCategory", invented.Error.Code);
        Assert.Equal("Import.Movement.InvalidCategory", alias.Error.Code);
        Assert.Equal(0, movement.Version);
        Assert.True(movement.Correct(new MovementCorrection(Category: " travel "), 0, Editor, Now).Value);
        Assert.Equal("Travel", movement.SuggestedCategory);
    }

    [Fact]
    public void An_office_category_can_be_chosen_only_while_the_office_offers_it()
    {
        var movement = Movement();
        string[] offered = ["Dog Walking"];

        var missing = movement.Correct(new MovementCorrection(Category: "Dog Walking"), 0, Editor, Now);
        var chosen = movement.Correct(new MovementCorrection(Category: " dog walking "), 0, Editor, Now, offered);
        var again = movement.Correct(new MovementCorrection(Category: "Dog Walking"), 1, Editor, Now, offered);

        Assert.Equal("Import.Movement.InvalidCategory", missing.Error.Code);
        Assert.True(chosen.Value);
        Assert.Equal("#Dog Walking", movement.SuggestedCategory);
        Assert.Equal("Dog Walking", MovementCategories.Normalize(movement.SuggestedCategory));
        // El historial guarda el nombre que se ve, sin la marca.
        var change = Assert.Single(movement.Changes, c => c.Field == MovementFields.Category);
        Assert.Equal(("Meals", "Dog Walking"), (change.OldValue, change.NewValue));
        Assert.False(again.Value);
        Assert.True(movement.Correct(new MovementCorrection(Category: "Rent"), 1, Editor, Now, offered).Value);
        Assert.Equal("Rent", movement.SuggestedCategory);
    }

    [Fact]
    public void What_the_ai_suggests_never_enters_as_an_office_category()
    {
        var movement = FinancialMovement
            .Create(Tenant, Customer, Document, Date, "Coffee shop", 12.5m, "USD", "debit", "#Dog Walking", 2)
            .Value;

        Assert.Equal(MovementCategories.Uncategorized, movement.SuggestedCategory);
    }

    [Fact]
    public void Choosing_the_category_an_old_text_already_reads_as_changes_nothing()
    {
        var movement = Movement();
        // Texto guardado antes del catálogo: se lee como "Transfer" sin reescribirse.
        typeof(FinancialMovement)
            .GetProperty(nameof(FinancialMovement.SuggestedCategory))!
            .SetValue(movement, "Transfers");

        Assert.False(movement.Correct(new MovementCorrection(Category: "Transfer"), 0, Editor, Now).Value);
        Assert.Equal("Transfers", movement.SuggestedCategory);
        Assert.Equal(0, movement.Version);

        Assert.True(movement.Correct(new MovementCorrection(Category: "Bank Fees"), 0, Editor, Now).Value);
        var change = Assert.Single(movement.Changes, c => c.Field == MovementFields.Category);
        Assert.Equal("Transfers", change.OldValue);
        Assert.Equal("Bank Fees", change.NewValue);
    }

    [Fact]
    public void A_new_movement_needs_review_and_has_no_history()
    {
        var movement = Movement();

        Assert.Equal(MovementReviewStatus.NeedsReview, movement.ReviewStatus);
        Assert.Equal(0, movement.Version);
        Assert.Null(movement.LastEditedAtUtc);
        Assert.Null(movement.LastEditedBy);
        Assert.Empty(movement.Changes);
    }

    [Fact]
    public void Correcting_text_keeps_the_extracted_value_in_the_history()
    {
        var movement = Movement();

        var changed = movement.Correct(
            new MovementCorrection(Description: "  Team lunch ", Category: "Travel"),
            expectedVersion: 0,
            Editor,
            Now
        );

        Assert.True(changed.Value);
        Assert.Equal("Team lunch", movement.Description);
        Assert.Equal("Travel", movement.SuggestedCategory);
        Assert.Equal(1, movement.Version);
        Assert.Equal(Now, movement.LastEditedAtUtc);
        Assert.Equal(Editor, movement.LastEditedBy);
        var description = movement.Changes.Single(c => c.Field == MovementFields.Description);
        Assert.Equal("Coffee shop", description.OldValue);
        Assert.Equal("Team lunch", description.NewValue);
        Assert.Null(description.Reason);
        Assert.Equal(Editor, description.ChangedBy);
        Assert.Equal(Now, description.ChangedAtUtc);
        Assert.Equal(Tenant, description.TenantId);
        Assert.Equal(movement.Id, description.MovementId);
        var category = movement.Changes.Single(c => c.Field == MovementFields.Category);
        Assert.Equal("Meals", category.OldValue);
        Assert.Equal("Travel", category.NewValue);
    }

    [Fact]
    public void Correcting_a_row_marks_it_reviewed_unless_another_status_is_chosen()
    {
        var corrected = Movement();
        corrected.Correct(new MovementCorrection(Description: "Team lunch"), 0, Editor, Now);

        Assert.Equal(MovementReviewStatus.Reviewed, corrected.ReviewStatus);
        Assert.False(corrected.RequiresReview);
        var status = corrected.Changes.Single(c => c.Field == MovementFields.Status);
        Assert.Equal("NeedsReview", status.OldValue);
        Assert.Equal("Reviewed", status.NewValue);

        var pending = Movement();
        pending.Correct(
            new MovementCorrection(Description: "Team lunch", Status: MovementReviewStatus.NeedsReview),
            0,
            Editor,
            Now
        );

        Assert.Equal(MovementReviewStatus.NeedsReview, pending.ReviewStatus);
        Assert.True(pending.RequiresReview);
        Assert.DoesNotContain(pending.Changes, c => c.Field == MovementFields.Status);
    }

    [Fact]
    public void Excluding_needs_a_reason_and_keeps_the_movement()
    {
        var movement = Movement();

        var missing = movement.Correct(
            new MovementCorrection(Status: MovementReviewStatus.Excluded, Reason: " "),
            0,
            Editor,
            Now
        );
        Assert.Equal("Import.Movement.ReasonRequired", missing.Error.Code);
        Assert.Equal(0, movement.Version);
        Assert.Empty(movement.Changes);

        var excluded = movement.Correct(
            new MovementCorrection(Status: MovementReviewStatus.Excluded, Reason: " Duplicate of page 3 "),
            0,
            Editor,
            Now
        );

        Assert.True(excluded.Value);
        Assert.Equal(MovementReviewStatus.Excluded, movement.ReviewStatus);
        Assert.Equal(12.5m, movement.Amount);
        Assert.Equal("Duplicate of page 3", Assert.Single(movement.Changes).Reason);
        // Cambiar solo el estado no es editar lo extraído: no pinta la marca "Edited".
        Assert.Null(movement.LastEditedAtUtc);
    }

    [Fact]
    public void An_excluded_movement_stays_excluded_when_only_its_text_is_corrected()
    {
        var movement = Movement();
        movement.Review(MovementReviewStatus.Excluded, "Internal transfer", Editor, Now);

        movement.Correct(new MovementCorrection(Description: "Transfer to savings"), 1, Editor, Now.AddMinutes(1));

        Assert.Equal(MovementReviewStatus.Excluded, movement.ReviewStatus);
        Assert.Equal(2, movement.Version);
    }

    [Fact]
    public void Amount_direction_and_date_need_a_reason_and_are_recorded()
    {
        var movement = Movement();

        var missing = movement.Correct(new MovementCorrection(Amount: 20m), 0, Editor, Now);
        Assert.Equal("Import.Movement.ReasonRequired", missing.Error.Code);
        Assert.Equal(12.5m, movement.Amount);

        var corrected = movement.Correct(
            new MovementCorrection(
                Amount: 20m,
                Direction: FinancialMovement.Credit,
                TransactionDate: new DateOnly(2025, 1, 15),
                Reason: "The statement shows a deposit"
            ),
            0,
            Editor,
            Now
        );

        Assert.True(corrected.Value);
        Assert.Equal(20m, movement.Amount);
        Assert.Equal(FinancialMovement.Credit, movement.Direction);
        Assert.Equal(new DateOnly(2025, 1, 15), movement.TransactionDate);
        Assert.Equal(1, movement.Version);
        Assert.Equal(
            [
                (MovementFields.Amount, "12.50", "20.00"),
                (MovementFields.Direction, "debit", "credit"),
                (MovementFields.TransactionDate, "2026-01-15", "2025-01-15"),
                (MovementFields.Status, "NeedsReview", "Reviewed"),
            ],
            movement.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ToArray()
        );
        Assert.All(movement.Changes, c => Assert.Equal("The statement shows a deposit", c.Reason));
    }

    [Fact]
    public void Invalid_corrections_are_failures_and_change_nothing()
    {
        (MovementCorrection Correction, string Code)[] cases =
        [
            (new(Description: " "), "Import.Movement.DescriptionRequired"),
            (new(Category: ""), "Import.Movement.CategoryRequired"),
            (new(Amount: 0m, Reason: "r"), "Import.Movement.InvalidAmount"),
            (new(Amount: FinancialMovement.MaxAmount + 1, Reason: "r"), "Import.Movement.InvalidAmount"),
            (new(Direction: "refund", Reason: "r"), "Import.Movement.InvalidDirection"),
            (new(TransactionDate: new DateOnly(1800, 1, 1), Reason: "r"), "Import.Movement.InvalidDate"),
        ];

        foreach (var (correction, code) in cases)
        {
            var movement = Movement();

            Assert.Equal(code, movement.Correct(correction, 0, Editor, Now).Error.Code);
            Assert.Equal(0, movement.Version);
            Assert.Empty(movement.Changes);
        }

        Assert.Equal(
            "Import.Movement.EditorRequired",
            Movement().Correct(new MovementCorrection(Description: "x"), 0, Guid.Empty, Now).Error.Code
        );
    }

    [Fact]
    public void A_stale_version_is_a_conflict()
    {
        var movement = Movement();
        movement.Correct(new MovementCorrection(Description: "First"), 0, Editor, Now);

        var stale = movement.Correct(new MovementCorrection(Description: "Second"), 0, Editor, Now);

        Assert.Equal("Import.Movement.VersionConflict", stale.Error.Code);
        Assert.Equal("First", movement.Description);
    }

    [Fact]
    public void Sending_the_same_values_changes_nothing()
    {
        var movement = Movement();

        var changed = movement.Correct(
            new MovementCorrection(Description: "Coffee shop", Category: "Meals"),
            0,
            Editor,
            Now
        );

        Assert.False(changed.Value);
        Assert.Equal(0, movement.Version);
        Assert.Equal(MovementReviewStatus.NeedsReview, movement.ReviewStatus);
        Assert.Empty(movement.Changes);
    }

    [Fact]
    public void Review_sets_the_status_once_and_excluding_still_needs_a_reason()
    {
        var movement = Movement();

        Assert.True(movement.Review(MovementReviewStatus.Reviewed, null, Editor, Now).Value);
        Assert.False(movement.Review(MovementReviewStatus.Reviewed, null, Editor, Now).Value);
        Assert.Equal(1, movement.Version);
        Assert.Equal(
            "Import.Movement.ReasonRequired",
            movement.Review(MovementReviewStatus.Excluded, null, Editor, Now).Error.Code
        );
        Assert.Equal(MovementReviewStatus.Reviewed, movement.ReviewStatus);
    }

    private static FinancialMovement Movement() =>
        FinancialMovement
            .Create(Tenant, Customer, Document, Date, "Coffee shop", 12.5m, "USD", "debit", "Meals", 2)
            .Value;

    [Fact]
    public void Reservation_counts_one_document_per_month_and_records_usage_once()
    {
        var now = new DateTime(2026, 3, 18, 10, 0, 0, DateTimeKind.Utc);

        Assert.Equal(
            "Import.Reservation.ModelRequired",
            AiProcessingReservation.Create(Tenant, Document, " ", now).Error.Code
        );
        Assert.Equal(
            "Import.DocumentRequired",
            AiProcessingReservation.Create(Tenant, Guid.Empty, "m", now).Error.Code
        );

        var reservation = AiProcessingReservation.Create(Tenant, Document, "gpt-5.4-mini", now).Value;
        Assert.Equal(new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), reservation.MonthStartUtc);
        Assert.True(reservation.RecordUsage(120, -5).IsSuccess);
        Assert.Equal(0, reservation.OutputTokens);
        Assert.Equal("Import.Reservation.AlreadyCompleted", reservation.RecordUsage(1, 1).Error.Code);
    }

    [Fact]
    public void Monthly_document_limit_comes_from_the_plan_and_falls_back_to_configuration()
    {
        var withPlan = TenantEntitlementsProjection.Create(Tenant, "enterprise", 1, ["financial_insights"], 200);
        // P11: el cupo de IA se reinicia el día de alta a medianoche de la oficina (el 15 en Nueva York).
        var anchored = TenantEntitlementsProjection.Create(
            Tenant,
            "enterprise",
            1,
            ["financial_insights"],
            200,
            new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc)
        );
        Assert.Equal(
            new DateTime(2026, 10, 15, 4, 0, 0, DateTimeKind.Utc),
            anchored.UsagePeriodStartUtc(
                new DateTime(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc),
                BuildingBlocks.TimeZones.ResolvedTimeZone.Resolve("America/New_York")
            )
        );
        var periodStart = new DateTime(2026, 10, 15, 4, 0, 0, DateTimeKind.Utc);
        Assert.Equal(
            periodStart,
            AiProcessingReservation
                .Create(Tenant, Document, "m", periodStart.AddDays(30), periodStart)
                .Value.MonthStartUtc
        );
        var withoutKey = TenantEntitlementsProjection.Create(Tenant, "enterprise", 1, ["financial_insights"], null);

        Assert.Equal(200, withPlan.MonthlyDocumentLimit(10));
        Assert.Equal(10, withoutKey.MonthlyDocumentLimit(10));
        Assert.True(withPlan.HasModule("FINANCIAL_INSIGHTS"));
        Assert.False(withPlan.HasModule("documents"));
    }
}
