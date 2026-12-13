using TaxVision.FinancialInsights.Infrastructure.Processing;

namespace TaxVision.FinancialInsights.Tests.Infrastructure;

public sealed class AccountNumberMaskerTests
{
    [Theory]
    [InlineData("Account Number: 000123456789", "Account Number: ····6789")]
    [InlineData("Account # 1234 5678 9012", "Account # ····9012")]
    [InlineData("Acct 1234-5678-9012", "Acct ····9012")]
    [InlineData("Primary account ending 000123456789   Page 1 of 4", "Primary account ending ····6789   Page 1 of 4")]
    [InlineData("Routing number 021000021", "Routing number ····0021")]
    [InlineData("Número de cuenta: 000123456789", "Número de cuenta: ····6789")]
    [InlineData("IBAN: GB29 NWBK 6016 1331 9268 19", "IBAN: ····6819")]
    public void A_number_next_to_an_account_label_keeps_only_its_last_four(string text, string masked) =>
        Assert.Equal(masked, Mask(text));

    // F1-09 (IA-04): el SSN no viaja al modelo, con guiones o junto a su rótulo.
    [Theory]
    [InlineData("Customer 123-45-6789 since 2020", "Customer ***-**-6789 since 2020")]
    [InlineData("SSN: 123456789", "SSN: *****6789")]
    [InlineData("Social Security No. 123 45 6789", "Social Security No. *** ** 6789")]
    public void A_social_security_number_keeps_only_its_last_four(string text, string masked) =>
        Assert.Equal(masked, Mask(text));

    [Theory]
    [InlineData("Account balance 12,345,678.90")]
    [InlineData("Account opened 01-05-2026")]
    [InlineData("Account summary 2026-01-01 2026-01-31")]
    [InlineData("Account 1234567")]
    [InlineData("01/05 CHECK 00012345678 1,250.00")]
    [InlineData("01/06 ONLINE PAYMENT REF 998877665544 VERIZON 89.99")]
    [InlineData("Account questions? Call 1-800-935-9935")]
    [InlineData("Statement period 01/01/2026 - 01/31/2026")]
    public void Amounts_dates_checks_and_references_are_left_exactly_as_they_are(string text) =>
        Assert.Equal(text, Mask(text));

    [Fact]
    public void The_same_number_is_hidden_everywhere_in_the_document_and_nothing_else_changes()
    {
        ExtractedPage[] pages =
        [
            new(1, "CHASE BANK\nAccount Number: 000123456789\nStatement period 01/01/2026 - 01/31/2026"),
            new(
                2,
                "01/05 TRANSFER FROM 000123456789 1,000.00\n01/06 COFFEE SHOP #4521 12.50\n01/07 CHECK 1042 250.00",
                [1, 2, 3],
                "image/png"
            ),
        ];

        var masked = AccountNumberMasker.Mask(pages);

        Assert.Equal("CHASE BANK\nAccount Number: ····6789\nStatement period 01/01/2026 - 01/31/2026", masked[0].Text);
        Assert.Equal(
            "01/05 TRANSFER FROM ····6789 1,000.00\n01/06 COFFEE SHOP #4521 12.50\n01/07 CHECK 1042 250.00",
            masked[1].Text
        );
        // La página sigue siendo la misma: número, imagen y tipo no se tocan.
        Assert.Equal(2, masked[1].Number);
        Assert.Equal([1, 2, 3], masked[1].ImageBytes);
        Assert.Equal("image/png", masked[1].ImageMediaType);
    }

    [Fact]
    public void A_document_without_account_labels_comes_back_untouched()
    {
        ExtractedPage[] pages = [new(1, "01/05 PAYROLL DEPOSIT 123456789012 2,400.00"), new(2, "")];

        Assert.Equal(pages, AccountNumberMasker.Mask(pages));
    }

    private static string Mask(string text) => AccountNumberMasker.Mask([new ExtractedPage(1, text)])[0].Text;
}
