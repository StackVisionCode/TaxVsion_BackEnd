using Minio.DataModel.ILM;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Storage;

/// <summary>
/// F2-01 (D-71): las versiones viejas del bucket principal vencen a los N días. Con 0 la regla no existe (se enciende
/// en producción después de revisar el censo). Nunca toca la versión actual ni las reglas que ya tiene el bucket.
/// </summary>
public sealed class NoncurrentVersionLifecycleTests
{
    [Fact]
    public void The_rule_expires_only_noncurrent_versions_after_the_given_days()
    {
        var xml = new LifecycleConfiguration([MainBucketLifecycle.NoncurrentVersionRule(30)]).MarshalXML();

        Assert.Contains("<ID>taxvision-noncurrent-versions</ID>", xml, StringComparison.Ordinal);
        Assert.Contains("<NoncurrentDays>30</NoncurrentDays>", xml, StringComparison.Ordinal);
        Assert.Contains("<Status>Enabled</Status>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Expiration>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Switched_off_and_absent_there_is_nothing_to_write()
    {
        var current = new LifecycleConfiguration([MainBucketLifecycle.AvatarRule()]);

        Assert.Null(MainBucketLifecycle.MergeNoncurrentVersionRule(current, 0));
        Assert.Null(MainBucketLifecycle.MergeNoncurrentVersionRule(null, 0));
    }

    [Fact]
    public void Switched_on_it_is_added_next_to_the_existing_rules()
    {
        var merged = MainBucketLifecycle.MergeNoncurrentVersionRule(
            new LifecycleConfiguration([MainBucketLifecycle.AvatarRule()]),
            30
        );

        Assert.Equal(
            [MainBucketLifecycle.AvatarRuleId, MainBucketLifecycle.NoncurrentVersionRuleId],
            merged!.Rules.Select(r => r.ID).ToArray()
        );
    }

    [Fact]
    public void It_is_a_no_op_when_the_rule_is_already_in_place_and_replaced_when_the_days_change()
    {
        var current = new LifecycleConfiguration([MainBucketLifecycle.NoncurrentVersionRule(30)]);

        Assert.Null(MainBucketLifecycle.MergeNoncurrentVersionRule(current, 30));
        var changed = MainBucketLifecycle.MergeNoncurrentVersionRule(current, 45);
        Assert.Equal(45u, Assert.Single(changed!.Rules).NoncurrentVersionExpirationObject.NoncurrentDays);
    }

    [Fact]
    public void Switched_off_after_being_on_the_rule_is_removed_and_the_others_stay()
    {
        var current = new LifecycleConfiguration([
            MainBucketLifecycle.AvatarRule(),
            MainBucketLifecycle.NoncurrentVersionRule(30),
        ]);

        var merged = MainBucketLifecycle.MergeNoncurrentVersionRule(current, 0);

        Assert.Equal([MainBucketLifecycle.AvatarRuleId], merged!.Rules.Select(r => r.ID).ToArray());
    }
}
