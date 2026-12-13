using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Tests.Domain;

/// <summary>PB-14 (D-95): revisión mensual de clientes archivados sin actividad; solo avisa, nunca borra.</summary>
public sealed class ArchivedClientReviewTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Privacy_settings_review_archived_clients_after_seven_years_by_default()
    {
        var settings = PrivacySettings.Defaults();

        Assert.Equal(7, settings.ArchivedClientReviewYears);
        Assert.True(settings.Update(45, 3, 0, Now).IsFailure);
        Assert.True(settings.Update(45, 3, 99, Now).IsFailure);
        Assert.True(settings.Update(45, 3, 10, Now).IsSuccess);
        Assert.Equal(10, settings.ArchivedClientReviewYears);

        // La firma vieja conserva los años de la revisión.
        Assert.True(settings.Update(30, 5, Now).IsSuccess);
        Assert.Equal(10, settings.ArchivedClientReviewYears);
    }

    [Fact]
    public void The_review_counts_from_the_configured_years_and_runs_once_a_month()
    {
        Assert.Equal(Now.AddYears(-7), ArchivedClientReview.CutoffFor(Now, 7));
        Assert.Equal(202612, ArchivedClientReview.PeriodOf(Now));

        var review = ArchivedClientReview.Record(Tenant, Now, 7, 4);

        Assert.True(review.IsSuccess);
        Assert.Equal(Tenant, review.Value.TenantId);
        Assert.Equal(202612, review.Value.Period);
        Assert.Equal(4, review.Value.StaleCount);
        Assert.Equal(7, review.Value.InactiveYears);
        Assert.Equal(Now.AddYears(-7), review.Value.CutoffUtc);
        Assert.True(ArchivedClientReview.Record(Tenant, Now, 7, 0).IsFailure);
    }
}
