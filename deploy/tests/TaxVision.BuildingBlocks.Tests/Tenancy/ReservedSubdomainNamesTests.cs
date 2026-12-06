using BuildingBlocks.Tenancy;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Tenancy;

/// <summary>La consola muestra la lista base por categorías y explica por qué un nombre está bloqueado.</summary>
public sealed class ReservedSubdomainNamesTests
{
    [Fact]
    public void The_categories_split_the_whole_base_list_in_order()
    {
        var categories = ReservedSubdomainNames.Categories;

        Assert.Equal(
            ["Infrastructure", "Product", "Security", "Government", "Brands", "BigTech", "OwnBrands"],
            categories.Select(category => category.Key)
        );
        Assert.Equal(ReservedSubdomainNames.BaseCount, categories.Sum(category => category.Names.Count));
        Assert.All(categories, category => Assert.NotEmpty(category.Names));
    }

    [Fact]
    public void The_rules_expose_the_patterns_that_block_more_than_exact_names()
    {
        var rules = ReservedSubdomainNames.Rules;

        Assert.Contains("fl", rules.StateCodes);
        Assert.Contains("{state}tax", rules.StatePatterns);
        Assert.Contains("irs", rules.RiskTerms);
        Assert.Contains("paypal", rules.Brands);
        Assert.Contains("admin-", rules.Prefixes);
        Assert.Contains("-refund", rules.Suffixes);
    }

    [Theory]
    [InlineData("www", "Exact", "Infrastructure", "www")]
    [InlineData("login", "Exact", "Product", "login")]
    [InlineData("irs", "Exact", "Government", "irs")]
    [InlineData("turbotax", "Exact", "Brands", "turbotax")]
    [InlineData("google", "Exact", "BigTech", "google")]
    [InlineData("taxoffix", "Exact", "OwnBrands", "taxoffix")]
    [InlineData("paypa1", "Exact", "Brands", "paypal")]
    [InlineData("fltax", "State", null, "fltax")]
    [InlineData("admin-rivera", "Prefix", null, "admin-")]
    [InlineData("rivera-refund", "Suffix", null, "-refund")]
    [InlineData("rivera-irs-help", "Token", null, "irs")]
    [InlineData("mypaypalshop", "Brand", null, "paypal")]
    public void Explain_names_the_rule_the_category_and_the_term(
        string slug,
        string rule,
        string? category,
        string term
    )
    {
        var match = ReservedSubdomainNames.Explain(slug);

        Assert.NotNull(match);
        Assert.Equal(rule, match!.Rule);
        Assert.Equal(category, match.Category);
        Assert.Equal(term, match.Term);
    }

    [Theory]
    [InlineData("rivera-tax")]
    [InlineData("blue-harbor")]
    [InlineData("www")]
    [InlineData("paypa1")]
    [InlineData("txrevenue")]
    [InlineData("secure-rivera")]
    [InlineData("rivera-official")]
    [InlineData("best-efile")]
    [InlineData("mytaxoffix")]
    [InlineData("")]
    public void Explain_agrees_with_IsReserved(string slug) =>
        Assert.Equal(ReservedSubdomainNames.IsReserved(slug), ReservedSubdomainNames.Explain(slug) is not null);
}
