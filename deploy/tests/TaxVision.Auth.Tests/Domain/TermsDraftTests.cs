using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>Legal Center: el borrador se edita libre, con su revisión; lo publicado no cambia.</summary>
public sealed class TermsDraftTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Operator = Guid.NewGuid();

    private static TermsDraft Draft(string markdown = "# Terms") =>
        TermsDraft.Create(TermsKind.TermsOfService, "2026-12", "en-US", markdown, null, Operator, Now).Value;

    [Fact]
    public void Create_starts_at_revision_one()
    {
        var draft = Draft();

        Assert.Equal(1, draft.Revision);
        Assert.Equal("2026-12", draft.Version);
        Assert.Equal(Operator, draft.UpdatedByUserId);
    }

    [Theory]
    [InlineData("", "en-US")]
    [InlineData("2026-12", "")]
    public void Create_rejects_missing_version_or_locale(string version, string locale)
    {
        var result = TermsDraft.Create(TermsKind.PrivacyPolicy, version, locale, "x", null, Operator, Now);

        Assert.True(result.IsFailure);
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("english")]
    [InlineData("en-us ")]
    public void Create_accepts_only_the_supported_languages(string locale)
    {
        var result = TermsDraft.Create(TermsKind.TermsOfService, "2026-12", locale, "x", null, Operator, Now);

        Assert.Equal(LegalErrors.LocaleInvalid.Code, result.Error.Code);
        Assert.True(
            TermsDraft.Create(TermsKind.TermsOfService, "2026-12", "es-US", "x", null, Operator, Now).IsSuccess
        );
    }

    [Fact]
    public void Create_rejects_a_document_over_the_limit()
    {
        var result = TermsDraft.Create(
            TermsKind.PrivacyPolicy,
            "v1",
            "en-US",
            new string('a', TermsDraft.MaxMarkdownLength + 1),
            null,
            Operator,
            Now
        );

        Assert.Equal("Legal.DocumentTooLong", result.Error.Code);
    }

    [Fact]
    public void Edit_with_the_revision_it_read_bumps_it()
    {
        var draft = Draft();
        var editor = Guid.NewGuid();

        var result = draft.Edit("2026-12a", "# New", 1, editor, Now.AddMinutes(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, draft.Revision);
        Assert.Equal("# New", draft.Markdown);
        Assert.Equal(editor, draft.UpdatedByUserId);
    }

    [Fact]
    public void Edit_with_an_old_revision_is_a_conflict()
    {
        var draft = Draft();
        draft.Edit("v2", "# Two", 1, Operator, Now);

        var result = draft.Edit("v3", "# Three", 1, Operator, Now);

        Assert.Equal("Legal.DraftConflict", result.Error.Code);
        Assert.Equal("# Two", draft.Markdown);
    }

    [Fact]
    public void Publish_keeps_reason_reacceptance_and_source()
    {
        var version = TermsVersion
            .Publish(
                TermsKind.TermsOfService,
                "2026-12",
                Guid.NewGuid(),
                new string('a', 64),
                "en-US",
                Operator,
                Now,
                publishedReason: "Editorial fixes after legal review",
                requiresReacceptance: false,
                sourceMarkdown: "# Terms"
            )
            .Value;

        Assert.Equal("Editorial fixes after legal review", version.PublishedReason);
        Assert.False(version.RequiresReacceptance);
        Assert.Equal("# Terms", version.SourceMarkdown);
    }

    [Fact]
    public void Publish_without_options_requires_reacceptance_as_today()
    {
        var version = TermsVersion
            .Publish(TermsKind.TermsOfService, "v1", Guid.NewGuid(), new string('a', 64), "en-US", Operator, Now)
            .Value;

        Assert.True(version.RequiresReacceptance);
        Assert.Null(version.PublishedReason);
    }
}
