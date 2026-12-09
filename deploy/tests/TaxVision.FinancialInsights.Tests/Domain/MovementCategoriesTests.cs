using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Tests.Domain;

public sealed class MovementCategoriesTests
{
    [Fact]
    public void An_office_category_is_stored_with_its_mark_and_read_by_its_name()
    {
        var stored = MovementCategories.Own(" Dog Walking ");

        Assert.Equal("#Dog Walking", stored);
        Assert.True(MovementCategories.IsOwn(stored));
        Assert.False(MovementCategories.IsOwn("Rent"));
        Assert.False(MovementCategories.IsOwn("#"));
        Assert.Equal("Dog Walking", MovementCategories.Normalize(stored));
        Assert.Equal("Dog Walking", MovementCategories.Shown(stored));
        Assert.Equal("Food", MovementCategories.Shown("Food"));
        Assert.Equal(["#dog walking"], MovementCategories.StoredAs("Dog Walking"));
        Assert.Contains("transfers", MovementCategories.StoredAs("Transfer"));
        // Lo que sugiere la IA nunca entra como categoría propia.
        Assert.Equal(MovementCategories.Uncategorized, MovementCategories.FromCatalog(stored));
        Assert.Equal("Meals", MovementCategories.FromCatalog("Food & drink"));
        Assert.True(MovementCategories.IsKnown("gasoline"));
        Assert.False(MovementCategories.IsKnown("Dog Walking"));
    }

    [Fact]
    public void The_catalog_is_closed_short_and_has_a_place_for_what_does_not_fit()
    {
        Assert.InRange(MovementCategories.All.Count, 25, 40);
        Assert.Equal(
            MovementCategories.All.Count,
            MovementCategories.All.Distinct(StringComparer.OrdinalIgnoreCase).Count()
        );
        Assert.Contains(MovementCategories.Uncategorized, MovementCategories.All);
        Assert.Equal(MovementCategories.Uncategorized, MovementCategories.All[^1]);
        Assert.All(MovementCategories.All, name => Assert.InRange(name.Length, 1, FinancialMovement.MaxCategoryLength));
        Assert.All(MovementCategories.All, name => Assert.Equal(name, MovementCategories.Normalize(name)));
    }

    [Theory]
    [InlineData("Transfer", "Transfer")]
    [InlineData("Transfers", "Transfer")]
    [InlineData("bank transfer", "Transfer")]
    [InlineData("Transfer to own account", "Transfer")]
    [InlineData("ACH Transfer", "Transfer")]
    [InlineData("Food & drink", "Meals")]
    [InlineData("Food and drink", "Meals")]
    [InlineData("Gasoline", "Fuel")]
    [InlineData("Bank Fee", "Bank Fees")]
    [InlineData("Software/Subscriptions", "Software & Subscriptions")]
    [InlineData("sales/income", "Income")]
    [InlineData("Deposits", "Deposit")]
    [InlineData("  meals ", "Meals")]
    [InlineData("OFFICE SUPPLIES", "Office Supplies")]
    public void Text_saved_before_the_catalog_reads_as_one_category(string stored, string category) =>
        Assert.Equal(category, MovementCategories.Normalize(stored));

    [Theory]
    [InlineData("Something the model made up")]
    [InlineData("Other")]
    [InlineData("")]
    [InlineData(null)]
    public void Text_nobody_recognises_reads_as_uncategorized(string? stored) =>
        Assert.Equal(MovementCategories.Uncategorized, MovementCategories.Normalize(stored));

    [Fact]
    public void Choosing_a_category_only_accepts_a_name_of_the_catalog()
    {
        Assert.True(MovementCategories.TryGet(" travel ", out var travel));
        Assert.Equal("Travel", travel);
        Assert.True(MovementCategories.TryGet("Uncategorized", out _));
        // Un alias sirve para leer lo guardado, no para elegir.
        Assert.False(MovementCategories.TryGet("Transfers", out _));
        Assert.False(MovementCategories.TryGet("Pets", out _));
        Assert.False(MovementCategories.TryGet(" ", out _));
        Assert.False(MovementCategories.TryGet(null, out _));
    }

    [Fact]
    public void Each_category_knows_every_saved_text_that_reads_as_it()
    {
        var transfer = MovementCategories.StoredAs("Transfer");

        Assert.Contains("transfer", transfer);
        Assert.Contains("transfers", transfer);
        Assert.Contains("bank transfer", transfer);
        Assert.DoesNotContain("meals", transfer);
        Assert.All(
            MovementCategories.Recognized,
            text => Assert.NotEqual(MovementCategories.Uncategorized, MovementCategories.Normalize(text))
        );
        Assert.DoesNotContain("uncategorized", MovementCategories.Recognized);
        Assert.DoesNotContain("other", MovementCategories.Recognized);
    }
}
