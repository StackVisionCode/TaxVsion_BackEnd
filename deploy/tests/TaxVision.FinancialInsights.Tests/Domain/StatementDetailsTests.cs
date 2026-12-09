using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Tests.Domain;

public sealed class StatementDetailsTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly DateOnly End = new(2026, 1, 31);

    [Fact]
    public void Details_are_cleaned_before_they_are_kept()
    {
        var details = StatementDetails.Create("  Chase   Bank ", "····1234", " Checking ", Start, End);

        Assert.Equal("Chase Bank", details.InstitutionName);
        Assert.Equal("1234", details.AccountLast4);
        Assert.Equal("checking", details.AccountType);
        Assert.Equal(Start, details.StatementStart);
        Assert.Equal(End, details.StatementEnd);
    }

    [Theory]
    [InlineData("000123456789", "6789")]
    [InlineData("1234-5678-9012", "9012")]
    [InlineData("x1234", "1234")]
    [InlineData("123", null)]
    [InlineData("ending in", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_the_last_four_digits_of_the_account_are_ever_kept(string? returned, string? kept) =>
        Assert.Equal(kept, StatementDetails.Create(null, returned, null, null, null).AccountLast4);

    [Fact]
    public void What_cannot_be_trusted_is_left_empty_instead_of_invented()
    {
        var inverted = StatementDetails.Create(" ", null, "crypto wallet", End, Start);
        var ancient = StatementDetails.Create(null, null, null, new DateOnly(1800, 1, 1), End);
        var longName = StatementDetails.Create(new string('b', 300), null, "CREDIT_CARD", Start, null);

        Assert.Null(inverted.InstitutionName);
        Assert.Null(inverted.AccountType);
        Assert.Null(inverted.StatementStart);
        Assert.Null(inverted.StatementEnd);
        Assert.Null(ancient.StatementStart);
        Assert.Equal(End, ancient.StatementEnd);
        Assert.Equal(StatementDetails.MaxInstitutionNameLength, longName.InstitutionName!.Length);
        Assert.Equal("credit_card", longName.AccountType);
        Assert.Equal(Start, longName.StatementStart);
    }

    [Fact]
    public void A_document_keeps_its_details_only_when_it_is_analyzed()
    {
        var batch = ImportBatch
            .Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()])
            .Value;
        var analyzed = batch.Documents[0];
        var plain = batch.Documents[1];
        foreach (var document in batch.Documents)
        {
            batch.MarkDocumentReady(document.Id);
            batch.StartProcessing(document.Id);
        }

        batch.CompleteDocument(
            analyzed.Id,
            false,
            StatementDetails.Create("Chase", "000123456789", "savings", Start, End)
        );
        batch.CompleteDocument(plain.Id, true);

        Assert.Equal("Chase", analyzed.InstitutionName);
        Assert.Equal("6789", analyzed.AccountLast4);
        Assert.Equal("savings", analyzed.AccountType);
        Assert.Equal(Start, analyzed.StatementStart);
        Assert.Equal(End, analyzed.StatementEnd);
        Assert.Null(plain.InstitutionName);
        Assert.Null(plain.AccountLast4);
        Assert.Null(plain.StatementStart);
    }
}
