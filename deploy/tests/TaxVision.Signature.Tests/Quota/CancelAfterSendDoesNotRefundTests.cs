namespace TaxVision.Signature.Tests.Quota;

/// <summary>Cancelar o rechazar después de enviar no devuelve la unidad.</summary>
public sealed class CancelAfterSendDoesNotRefundTests
{
    [Fact]
    public async Task Canceling_a_sent_request_keeps_the_unit_consumed()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        Assert.True((await harness.SendAsync(request)).IsSuccess);

        var result = await harness.CancelAsync(request);

        Assert.True(result.IsSuccess);
        var usage = harness.CurrentUsage();
        Assert.Equal(1, usage.Used);
        Assert.Equal(0, usage.Reserved);
    }

    [Fact]
    public async Task Rejecting_a_sent_request_keeps_the_unit_consumed()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        Assert.True((await harness.SendAsync(request)).IsSuccess);

        var rejected = request.MarkSignerRejected(request.Signers.First().Id, DateTime.UtcNow, "no", null, null);

        Assert.True(rejected.IsSuccess);
        Assert.Equal(1, harness.CurrentUsage().Used);
    }
}
