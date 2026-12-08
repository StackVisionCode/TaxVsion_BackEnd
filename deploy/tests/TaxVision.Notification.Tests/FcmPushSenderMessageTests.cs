using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Infrastructure.Push;

namespace TaxVision.Notification.Tests;

/// <summary>Armado del mensaje FCM: TTL explícito para Android y web; sin TTL, lo de siempre.</summary>
public sealed class FcmPushSenderMessageTests
{
    [Fact]
    public void Explicit_ttl_is_applied_to_android_and_web()
    {
        var android = FcmPushSender.BuildMessage(
            new PushMessage("t", PushPlatform.Fcm, "T", "B", TimeToLive: TimeSpan.FromSeconds(45))
        );
        var web = FcmPushSender.BuildMessage(
            new PushMessage("t", PushPlatform.Web, "T", "B", TimeToLive: TimeSpan.FromSeconds(45))
        );

        Assert.Equal(TimeSpan.FromSeconds(45), android.Android!.TimeToLive);
        Assert.Equal("45", web.Webpush!.Headers["TTL"]);
    }

    // Con Notification, Android muestra un aviso común y no despierta la app.
    [Fact]
    public void Data_only_push_has_no_visible_notification()
    {
        var android = FcmPushSender.BuildMessage(
            new PushMessage(
                "t",
                PushPlatform.Fcm,
                string.Empty,
                string.Empty,
                new Dictionary<string, string> { ["type"] = "call.incoming" }
            )
            {
                DataOnly = true,
            }
        );

        Assert.Null(android.Notification);
        Assert.Null(android.Android!.Notification);
        Assert.Equal(FirebaseAdmin.Messaging.Priority.High, android.Android.Priority);
        Assert.Equal("call.incoming", android.Data["type"]);
    }

    // Firebase rechaza el push entero si el enlace no es https (en local es http://localhost).
    [Theory]
    [InlineData("https://office.taxoffix.io/client/calls", "https://office.taxoffix.io/client/calls")]
    [InlineData("http://localhost:4300/client/calls", null)]
    [InlineData("/client/calls", null)]
    public void Web_link_is_sent_only_when_it_is_https(string link, string? expected)
    {
        var web = FcmPushSender.BuildMessage(new PushMessage("t", PushPlatform.Web, "T", "B", Link: link));

        Assert.Equal(expected, web.Webpush!.FcmOptions?.Link);
    }

    [Fact]
    public void Without_ttl_android_keeps_one_hour()
    {
        var android = FcmPushSender.BuildMessage(new PushMessage("t", PushPlatform.Fcm, "T", "B"));
        var web = FcmPushSender.BuildMessage(new PushMessage("t", PushPlatform.Web, "T", "B"));

        Assert.Equal(TimeSpan.FromHours(1), android.Android!.TimeToLive);
        Assert.False(web.Webpush?.Headers?.ContainsKey("TTL") ?? false);
    }

    [Fact]
    public void Campaign_push_goes_with_normal_priority_and_low_web_urgency()
    {
        var android = FcmPushSender.BuildMessage(
            new PushMessage("t", PushPlatform.Fcm, "T", "B", TimeToLive: TimeSpan.FromHours(24))
            {
                Priority = PushPriority.Normal,
            }
        );
        var web = FcmPushSender.BuildMessage(
            new PushMessage("t", PushPlatform.Web, "T", "B") { Priority = PushPriority.Normal }
        );

        Assert.Equal(FirebaseAdmin.Messaging.Priority.Normal, android.Android!.Priority);
        Assert.Equal(TimeSpan.FromHours(24), android.Android.TimeToLive);
        Assert.Equal("low", web.Webpush!.Headers["Urgency"]);
    }

    [Fact]
    public void Transactional_push_keeps_high_priority()
    {
        var android = FcmPushSender.BuildMessage(new PushMessage("t", PushPlatform.Fcm, "T", "B"));
        var web = FcmPushSender.BuildMessage(new PushMessage("t", PushPlatform.Web, "T", "B"));

        Assert.Equal(FirebaseAdmin.Messaging.Priority.High, android.Android!.Priority);
        Assert.False(web.Webpush?.Headers?.ContainsKey("Urgency") ?? false);
    }
}
