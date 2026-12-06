using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.CloudStorage.Application.Administration;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>El backfill de carpetas exige motivo antes de tocar archivos (sin repositorio: si lo usara, fallaría).</summary>
public sealed class BackfillSystemFoldersCommandTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too short")]
    public async Task Missing_reason_is_rejected(string? reason)
    {
        var result = await BackfillSystemFoldersHandler.Handle(
            new BackfillSystemFoldersCommand(null, true, 200, reason!),
            null!,
            null!,
            null!,
            null!,
            NullLogger<BackfillSystemFoldersCommand>.Instance,
            null!,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Validation.Failed", result.Error.Code);
    }
}
