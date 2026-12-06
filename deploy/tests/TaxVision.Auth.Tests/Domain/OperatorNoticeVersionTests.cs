using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Platform.Events;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>Texto del aviso §7216 (DV2-22): versionado, inmutable al publicar y con dos personas.</summary>
public sealed class OperatorNoticeVersionTests
{
    private static readonly Guid Author = Guid.NewGuid();
    private static readonly Guid Publisher = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    internal static string ValidText(char fill = 'a') =>
        "I will keep taxpayer information confidential under IRC 7216. " + new string(fill, 200);

    [Fact]
    public void Publisher_must_differ_from_author()
    {
        var notice = OperatorNoticeVersion.Draft(ValidText(), Author, Now).Value;

        var self = notice.Publish(1, Author, "First version of the notice", Now);
        var other = notice.Publish(1, Publisher, "First version of the notice", Now);

        Assert.Equal(OperatorNoticeErrors.SelfPublish, self.Error);
        Assert.True(other.IsSuccess);
        Assert.Equal(OperatorNoticeStatus.Published, notice.Status);
        Assert.Equal(1, notice.Version);
        Assert.Equal(Publisher, notice.PublishedByUserId);
        var published = Assert.IsType<OperatorNoticePublished>(Assert.Single(notice.DomainEvents));
        Assert.Equal(notice.Id, published.NoticeVersionId);
        Assert.Equal(1, published.Version);
    }

    [Fact]
    public void Published_text_is_immutable()
    {
        var notice = OperatorNoticeVersion.Draft(ValidText(), Author, Now).Value;
        notice.Publish(1, Publisher, "First version of the notice", Now);
        var (text, hash) = (notice.Text, notice.ContentHash);

        var again = notice.Publish(2, Guid.NewGuid(), "Second try on the same text", Now.AddDays(1));

        Assert.Equal(OperatorNoticeErrors.PublishedIsImmutable, again.Error);
        Assert.Equal(1, notice.Version);
        Assert.Equal(text, notice.Text);
        Assert.Equal(hash, notice.ContentHash);
        Assert.Equal(Publisher, notice.PublishedByUserId);
    }

    [Fact]
    public void Hash_matches_text()
    {
        var notice = OperatorNoticeVersion.Draft("  " + ValidText() + "  ", Author, Now).Value;

        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ValidText())));
        Assert.Equal(ValidText(), notice.Text);
        Assert.Equal(expected, notice.ContentHash);
        Assert.Equal(OperatorNoticeStatus.Draft, notice.Status);
        Assert.Null(notice.Version);
        Assert.Equal(PlatformTenant.Id, notice.TenantId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("too short")]
    public void Text_must_have_between_200_and_20000_characters(string? text)
    {
        Assert.Equal(OperatorNoticeErrors.TextInvalid, OperatorNoticeVersion.Draft(text, Author, Now).Error);
        Assert.Equal(
            OperatorNoticeErrors.TextInvalid,
            OperatorNoticeVersion.Draft(new string('x', 20_001), Author, Now).Error
        );
    }

    [Fact]
    public void Publishing_needs_a_reason()
    {
        var notice = OperatorNoticeVersion.Draft(ValidText(), Author, Now).Value;

        Assert.True(notice.Publish(1, Publisher, "short", Now).IsFailure);
        Assert.Equal(OperatorNoticeStatus.Draft, notice.Status);
    }
}
