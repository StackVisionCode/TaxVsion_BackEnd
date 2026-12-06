using System.Reflection;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Admin;
using TaxVision.Signature.Application.Audit;
using TaxVision.Signature.Application.Delivery;
using TaxVision.Signature.Application.Sealing;
using Xunit;

namespace TaxVision.Signature.Tests.Application;

/// <summary>Las 7 reparaciones de plataforma reciben un logger: el motivo queda escrito, no solo validado.</summary>
public sealed class RepairReasonLoggingTests
{
    public static TheoryData<Type> RepairHandlers =>
        new()
        {
            typeof(ReassignSealedDocumentOwnersHandler),
            typeof(RedeclareFileSourcesHandler),
            typeof(BackfillCustomerPortalCopiesHandler),
            typeof(ReconcileCompletionHandler),
            typeof(ResealSignatureRequestHandler),
            typeof(BackfillSealedAuditLinesHandler),
            typeof(BackfillCompletedAuditLinesHandler),
        };

    [Theory]
    [MemberData(nameof(RepairHandlers))]
    public void Repair_handler_receives_a_logger(Type handler)
    {
        var handle = handler.GetMethod("Handle", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Contains(
            handle.GetParameters(),
            parameter =>
                parameter.ParameterType.IsGenericType
                && parameter.ParameterType.GetGenericTypeDefinition() == typeof(ILogger<>)
        );
    }
}
