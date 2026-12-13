using TaxVision.Signature.Application.Audit;

namespace TaxVision.Signature.Tests.Audit;

/// <summary>SP-05: la verificación pública del acta no muestra datos de los demás firmantes.</summary>
public sealed class PublicAuditPayloadTests
{
    [Fact]
    public void Ip_user_agent_and_reasons_are_removed()
    {
        var json = PublicAuditPayload.Redact(
            """{"SignerId":"s1","SignedAtUtc":"2026-01-01T00:00:00Z","ClientIp":"203.0.113.7","UserAgent":"Mozilla","Reason":"wrong amount","RejectionReason":"x"}"""
        );

        Assert.DoesNotContain("203.0.113.7", json);
        Assert.DoesNotContain("Mozilla", json);
        Assert.DoesNotContain("wrong amount", json);
        Assert.DoesNotContain("RejectionReason", json);
        Assert.Contains("\"SignerId\":\"s1\"", json);
        Assert.Contains("SignedAtUtc", json);
    }

    [Fact]
    public void The_ptin_keeps_only_its_last_four_digits()
    {
        var json = PublicAuditPayload.Redact("""{"PtinOrEfin":"P01234567","PreparerDisplayName":"Ana"}""");

        Assert.DoesNotContain("P01234567", json);
        Assert.Contains("4567", json);
        Assert.Contains("Ana", json);
    }

    [Fact]
    public void A_payload_that_is_not_json_is_not_echoed()
    {
        Assert.Equal("{}", PublicAuditPayload.Redact("ClientIp=203.0.113.7"));
    }
}
