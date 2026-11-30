namespace TaxVision.Signature.Tests.Quota;

/// <summary>
/// El firmante nunca se bloquea: firmar, rechazar, verificar y finalizar no reciben la cuota, así que con la cuota a
/// cero siguen funcionando. Solo los casos de uso de envío la conocen.
/// </summary>
public sealed class SigningNeverChecksQuotaTests
{
    [Theory]
    [InlineData("SubmitSignatureHandler")]
    [InlineData("RejectSignatureHandler")]
    [InlineData("AcceptConsentHandler")]
    [InlineData("VerifyPinHandler")]
    [InlineData("VerifyChallengeHandler")]
    [InlineData("IssueVerificationChallengeHandler")]
    [InlineData("ViewPublicSignerHandler")]
    [InlineData("GetPublicDocumentHandler")]
    [InlineData("SignAsPreparerHandler")]
    [InlineData("ReconcileCompletionHandler")]
    [InlineData("PersistSealedDocumentsHandler")]
    public void Signing_and_finalizing_do_not_receive_the_quota(string handler)
    {
        Assert.False(QuotaUsers.Uses(handler), handler);
    }

    [Fact]
    public void Only_the_sending_use_cases_receive_the_quota()
    {
        Assert.Equal(
            [
                "CancelScheduleHandler",
                "CancelSignatureRequestHandler",
                "GetEffectiveSignatureLimitsHandler",
                "PublishSignatureUsageSummaryHandler",
                "ScheduleSendHandler",
                "SendSignatureRequestHandler",
            ],
            QuotaUsers.All()
        );
    }
}
