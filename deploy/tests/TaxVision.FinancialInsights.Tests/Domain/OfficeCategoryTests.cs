using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;

namespace TaxVision.FinancialInsights.Tests.Domain;

public sealed class OfficeCategoryTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 8, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_name_is_cleaned_and_keeps_how_it_was_written()
    {
        var category = OfficeCategory.Create(Tenant, "  Dog   Walking & Co. ", User, Now).Value;

        Assert.Equal("Dog Walking & Co.", category.Name);
        Assert.Equal("DOG WALKING & CO.", category.NormalizedName);
        Assert.Equal(Tenant, category.TenantId);
        Assert.Equal(User, category.CreatedBy);
        Assert.True(category.IsActive);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("#Pets")]
    [InlineData("Pets: dogs")]
    [InlineData("-Pets")]
    [InlineData("This name is far too long to be a category")]
    public void A_name_that_cannot_be_shown_well_is_refused(string? name) =>
        Assert.Equal("Import.Category.InvalidName", OfficeCategory.Create(Tenant, name, User, Now).Error.Code);

    [Theory]
    [InlineData("Rent")]
    [InlineData("rent")]
    [InlineData("Gasoline")]
    [InlineData("Uncategorized")]
    public void A_name_the_catalog_already_reads_is_refused(string name) =>
        Assert.Equal("Import.Category.Reserved", OfficeCategory.Create(Tenant, name, User, Now).Error.Code);

    [Fact]
    public void Archiving_is_remembered_and_creating_it_again_brings_it_back()
    {
        var category = OfficeCategory.Create(Tenant, "Pets", User, Now).Value;

        Assert.True(category.Archive(User, Now.AddDays(1)));
        Assert.False(category.Archive(User, Now.AddDays(2)));
        Assert.False(category.IsActive);
        Assert.Equal(Now.AddDays(1), category.ArchivedAtUtc);
        category.Restore("PETS");

        Assert.True(category.IsActive);
        Assert.Equal("PETS", category.Name);
        Assert.Null(category.ArchivedBy);
    }

    [Fact]
    public void The_limit_per_office_starts_at_thirty_and_stays_in_range()
    {
        var policy = OfficeCategoryPolicy.Initial(Now);

        Assert.Equal(30, policy.Limit);
        Assert.Equal("OfficeCategoryPolicy.InvalidLimit", policy.ChangeLimit(-1, User, Now).Error.Code);
        Assert.Equal("OfficeCategoryPolicy.InvalidLimit", policy.ChangeLimit(201, User, Now).Error.Code);
        Assert.False(policy.ChangeLimit(30, User, Now).Value);
        Assert.True(policy.ChangeLimit(50, User, Now.AddHours(1)).Value);
        Assert.Equal((50, User), (policy.Limit, policy.UpdatedByUserId));
    }
}
