using BuildingBlocks.Platform.OperatorAudit;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Platform;

public sealed class AuditSnapshotGuardTests
{
    [Theory]
    [InlineData("ssn")]
    [InlineData("SSN")]
    [InlineData("itin")]
    [InlineData("ein")]
    [InlineData("efin")]
    [InlineData("taxIdentifier")]
    [InlineData("tax_identifier")]
    [InlineData("password")]
    [InlineData("newPassword")]
    [InlineData("accessToken")]
    [InlineData("clientSecret")]
    [InlineData("accountNumber")]
    [InlineData("routing-number")]
    public void Rejects_sensitive_keys(string key)
    {
        var nested = new Dictionary<string, object?>
        {
            ["items"] = new object[] { new Dictionary<string, object?> { [key] = "x" } },
        };

        var result = AuditSnapshotGuard.Serialize(nested);

        Assert.True(result.IsFailure);
        Assert.Equal(AuditSnapshotGuard.Rejected.Code, result.Error.Code);
    }

    [Fact]
    public void Rejects_long_text()
    {
        var result = AuditSnapshotGuard.Serialize(new { note = new string('a', AuditSnapshotGuard.MaxTextLength + 1) });

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Accepts_harmless_keys_that_contain_short_codes()
    {
        // "reinstated" contiene "ein" y "accessibility" no es un token: no deben rechazarse.
        var result = AuditSnapshotGuard.Serialize(new { reinstated = true, status = "Active" });

        Assert.True(result.IsSuccess);
        Assert.Equal("{\"reinstated\":true,\"status\":\"Active\"}", result.Value);
    }

    [Fact]
    public void Null_snapshot_is_null_json()
    {
        var result = AuditSnapshotGuard.Serialize(null);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value);
    }
}
