using System.Reflection;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Administration;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>El backfill de carpetas recibe un logger: el motivo queda escrito, no solo validado.</summary>
public sealed class BackfillSystemFoldersLoggingTests
{
    [Fact]
    public void Backfill_handler_receives_a_logger()
    {
        var handle = typeof(BackfillSystemFoldersHandler).GetMethod(
            "Handle",
            BindingFlags.Public | BindingFlags.Static
        )!;
        Assert.Contains(
            handle.GetParameters(),
            parameter =>
                parameter.ParameterType.IsGenericType
                && parameter.ParameterType.GetGenericTypeDefinition() == typeof(ILogger<>)
        );
    }
}
