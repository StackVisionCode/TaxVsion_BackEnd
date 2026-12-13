using TaxVision.Customer.Application.Customers.FromForms;
using TaxVision.Customer.Domain.Customers;

namespace TaxVision.Customer.Tests.Application;

/// <summary>PB-10: el cliente que nace de un formulario público no queda con el SMS encendido sin pedirlo.</summary>
public sealed class CustomerFormDraftTests
{
    [Fact]
    public void A_client_created_from_a_form_starts_with_sms_off()
    {
        var draft = new CustomerFormDraft
        {
            Kind = CustomerKind.Individual,
            FirstName = "Ana",
            LastName = "Diaz",
            PrimaryEmail = "ana@example.com",
            Language = Language.En,
        };

        var command = draft.ToCommand(Guid.NewGuid(), Guid.NewGuid());

        Assert.False(command.SmsEnabled);
        Assert.True(command.EmailEnabled); // avisos de servicio por correo
    }

    [Fact]
    public void The_form_can_turn_sms_on_when_the_person_chooses_it()
    {
        var draft = new CustomerFormDraft
        {
            Kind = CustomerKind.Individual,
            PrimaryEmail = "ana@example.com",
            Language = Language.En,
            SmsEnabled = true,
        };

        Assert.True(draft.ToCommand(Guid.NewGuid(), Guid.NewGuid()).SmsEnabled);
    }
}
