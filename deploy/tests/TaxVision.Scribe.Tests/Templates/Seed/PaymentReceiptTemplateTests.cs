using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>F59: el recibo por correo sirve para cualquier cobro; no habla de renovación ni de una tarjeta.</summary>
public sealed class PaymentReceiptTemplateTests
{
    private static readonly FluidParser Parser = new();

    [Fact]
    public void It_says_what_was_paid_and_links_to_billing_history()
    {
        var html = Render(context =>
        {
            context.SetValue("discount_amount", "$3.00");
            context.SetValue("discount_label", "Promo code SPRI...0420");
        });

        Assert.Contains("$25.00", html);
        Assert.Contains("Wallet top-up", html);
        Assert.Contains("Promo code SPRI...0420", html);
        Assert.Contains("href=\"https://www.taxoffix.io/account/billing\"", html);
        Assert.DoesNotContain("renewal", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("card", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Without_a_discount_it_does_not_mention_one()
    {
        Assert.DoesNotContain("discount", Render(_ => { }), StringComparison.OrdinalIgnoreCase);
    }

    private static string Render(Action<TemplateContext> more)
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "subscription.payment_receipt.v1"
        );
        var context = new TemplateContext();
        context.SetValue("first_name", "Ada");
        context.SetValue("amount", "$25.00");
        context.SetValue("item_description", "Wallet top-up");
        context.SetValue("receipt_url", "https://www.taxoffix.io/account/billing");
        more(context);
        return Parser.Parse(seed.Html).Render(context);
    }
}
