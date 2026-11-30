using System.Reflection;
using BuildingBlocks.Quotas;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.Requests.Commands.Send;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>Reenviar a un firmante, extender, recordar y entregar el firmado no crean otra solicitud: no consumen.</summary>
public sealed class ResendExtendRemindDoNotConsumeTests
{
    [Theory]
    [InlineData("ResendSignerInvitationHandler")]
    [InlineData("ExtendExpirationHandler")]
    [InlineData("IssueDeliveriesHandler")]
    [InlineData("ResendDeliveryHandler")]
    [InlineData("RequestNewDeliveryLinkHandler")]
    [InlineData("CreateCustomerPortalCopiesHandler")]
    public void Follow_ups_on_a_sent_request_do_not_receive_the_quota(string handler)
    {
        Assert.False(QuotaUsers.Uses(handler), handler);
    }
}

/// <summary>Handlers de Signature.Application cuyo <c>Handle</c> recibe la cuota o el libro.</summary>
internal static class QuotaUsers
{
    public static bool Uses(string handlerName) => All().Contains(handlerName);

    public static IReadOnlyList<string> All() =>
        typeof(SendSignatureRequestHandler)
            .Assembly.GetTypes()
            .Where(type => type.IsAbstract && type.IsSealed && type.Name.EndsWith("Handler", StringComparison.Ordinal))
            .Where(type =>
                type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Where(method => method.Name == "Handle")
                    .SelectMany(method => method.GetParameters())
                    .Any(parameter =>
                        parameter.ParameterType == typeof(SignatureRequestQuota)
                        || parameter.ParameterType == typeof(IQuotaLedger)
                    )
            )
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToList();
}
