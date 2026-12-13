using System.Reflection;
using BuildingBlocks.Web.Security;
using TaxVision.Growth.Api.Controllers;

namespace TaxVision.Growth.Tests.Api;

/// <summary>Activar o revocar códigos y decidir premios de referidos piden una reautenticación reciente.</summary>
public sealed class GrowthAdminStepUpTests
{
    [Theory]
    [InlineData(typeof(CodesController), nameof(CodesController.Activate))]
    [InlineData(typeof(CodesController), nameof(CodesController.Reactivate))]
    [InlineData(typeof(CodesController), nameof(CodesController.Revoke))]
    [InlineData(typeof(CodesController), nameof(CodesController.Suspend))]
    [InlineData(typeof(ReferralRewardsAdminController), nameof(ReferralRewardsAdminController.Flag))]
    [InlineData(typeof(ReferralRewardsAdminController), nameof(ReferralRewardsAdminController.Release))]
    [InlineData(typeof(ReferralRewardsAdminController), nameof(ReferralRewardsAdminController.Reject))]
    [InlineData(typeof(ReferralRewardsAdminController), nameof(ReferralRewardsAdminController.RetryReversal))]
    [InlineData(typeof(ReferralRewardsAdminController), nameof(ReferralRewardsAdminController.WriteOffReversal))]
    [InlineData(typeof(ReferralRewardsAdminController), nameof(ReferralRewardsAdminController.UpdateReversalSettings))]
    [InlineData(typeof(CodesController), nameof(CodesController.Create))]
    [InlineData(typeof(CodesController), nameof(CodesController.Send))]
    [InlineData(typeof(CodesController), nameof(CodesController.Reveal))]
    [InlineData(typeof(CodesController), nameof(CodesController.Rotate))]
    [InlineData(typeof(CodesController), nameof(CodesController.PublishRule))]
    [InlineData(typeof(CodesController), nameof(CodesController.UpdateScopes))]
    [InlineData(typeof(CodesController), nameof(CodesController.ForceCommitLateReservation))]
    [InlineData(typeof(ReferralCodesAdminController), nameof(ReferralCodesAdminController.Generate))]
    [InlineData(typeof(ReferralCodesAdminController), nameof(ReferralCodesAdminController.Revoke))]
    [InlineData(typeof(ReferralProgramsAdminController), nameof(ReferralProgramsAdminController.Create))]
    [InlineData(typeof(ReferralProgramsAdminController), nameof(ReferralProgramsAdminController.UpdatePolicy))]
    [InlineData(typeof(ReferralProgramsAdminController), nameof(ReferralProgramsAdminController.Activate))]
    [InlineData(typeof(ReferralProgramsAdminController), nameof(ReferralProgramsAdminController.Suspend))]
    [InlineData(typeof(ReferralFraudReviewsAdminController), nameof(ReferralFraudReviewsAdminController.Approve))]
    [InlineData(typeof(ReferralFraudReviewsAdminController), nameof(ReferralFraudReviewsAdminController.Reject))]
    public void Money_writes_require_recent_authentication(Type controller, string action)
    {
        var stepUp = controller.GetMethod(action)!.GetCustomAttribute<RequireRecentAuthenticationAttribute>();

        Assert.NotNull(stepUp);
        Assert.Equal(10, stepUp.Minutes);
    }

    [Theory]
    [InlineData(typeof(CodesController), nameof(CodesController.List))]
    [InlineData(typeof(ReferralRewardsAdminController), nameof(ReferralRewardsAdminController.List))]
    public void Reads_do_not_require_recent_authentication(Type controller, string action)
    {
        Assert.Null(controller.GetMethod(action)!.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.Null(controller.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }
}
