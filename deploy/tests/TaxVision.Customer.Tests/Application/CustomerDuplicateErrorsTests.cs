using TaxVision.Customer.Application.Customers;

namespace TaxVision.Customer.Tests.Application;

public sealed class CustomerDuplicateErrorsTests
{
    [Fact]
    public void DuplicateFound_keeps_the_message_and_sends_the_match_in_params()
    {
        var existingId = Guid.Parse("3f2c0a4e-1b2d-4c5e-8f90-123456789abc");

        var error = CustomerDuplicateErrors.DuplicateFound(existingId, "Jane Doe", "email");

        Assert.Equal("Customer.DuplicateFound", error.Code);
        Assert.Equal(
            "A customer matching by email already exists in this tenant: Jane Doe (3f2c0a4e-1b2d-4c5e-8f90-123456789abc).",
            error.Message
        );
        Assert.Equal("email", error.Params?["matchedBy"]);
        Assert.Equal("Jane Doe", error.Params?["existingDisplayName"]);
        Assert.Equal(existingId, error.Params?["existingCustomerId"]);
    }
}
