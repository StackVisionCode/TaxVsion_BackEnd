using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.TenantDomains.ReservedSubdomains;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Lista extra de subdominios reservados que se edita desde la consola.</summary>
public sealed class ReservedSubdomainCommandsTests
{
    private const string Reason = "Brand of a partner office.";

    [Fact]
    public async Task Adding_a_name_saves_it_and_records_the_audit()
    {
        var names = new FakeReservedSubdomains();
        var unitOfWork = new FakeUnitOfWork();
        var bus = new FakeMessageBus();

        var result = await AddReservedSubdomainHandler.Handle(
            new AddReservedSubdomainCommand(
                AuthOperatorStamps.OperatorId,
                " Blue-Harbor ",
                Reason,
                AuthOperatorStamps.Operator
            ),
            names,
            new FakeTenantDomainRepository(),
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("blue-harbor", result.Value.Entry.Slug);
        Assert.False(result.Value.UsedByOffice);
        Assert.Single(names.Entries);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
        var audit = AuthOperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ReservedSubdomainAudit.Added, audit.Action);
    }

    [Fact]
    public async Task A_name_an_office_already_uses_is_saved_with_a_warning()
    {
        var result = await AddReservedSubdomainHandler.Handle(
            new AddReservedSubdomainCommand(AuthOperatorStamps.OperatorId, "blue-harbor", Reason),
            new FakeReservedSubdomains(),
            new FakeTenantDomainRepository { SlugTaken = true },
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.UsedByOffice);
    }

    [Theory]
    [InlineData("turbotax", "ReservedSubdomain.AlreadyInBase")]
    [InlineData("blueharb0r", "ReservedSubdomain.Duplicate")]
    [InlineData("bad_name", "TenantDomain.SlugInvalid")]
    public async Task Base_names_duplicates_and_bad_names_are_refused(string slug, string code)
    {
        var unitOfWork = new FakeUnitOfWork();

        var result = await AddReservedSubdomainHandler.Handle(
            new AddReservedSubdomainCommand(AuthOperatorStamps.OperatorId, slug, Reason),
            new FakeReservedSubdomains("blue-harbor"),
            new FakeTenantDomainRepository(),
            unitOfWork,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Adding_without_a_reason_is_refused()
    {
        var result = await AddReservedSubdomainHandler.Handle(
            new AddReservedSubdomainCommand(AuthOperatorStamps.OperatorId, "blue-harbor", "short"),
            new FakeReservedSubdomains(),
            new FakeTenantDomainRepository(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
    }

    [Fact]
    public async Task Removing_a_name_deletes_it_and_records_the_audit()
    {
        var names = new FakeReservedSubdomains("blue-harbor");
        var bus = new FakeMessageBus();

        var result = await RemoveReservedSubdomainHandler.Handle(
            new RemoveReservedSubdomainCommand(names.Entries[0].Id, Reason, AuthOperatorStamps.Operator),
            names,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(names.Entries);
        Assert.Equal(ReservedSubdomainAudit.Removed, AuthOperatorStamps.SingleAudit(bus.Published).Action);
    }

    [Fact]
    public async Task Removing_an_unknown_name_is_not_found()
    {
        var result = await RemoveReservedSubdomainHandler.Handle(
            new RemoveReservedSubdomainCommand(Guid.NewGuid(), Reason),
            new FakeReservedSubdomains(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal(ReservedSubdomainErrors.NotFound.Code, result.Error.Code);
    }

    [Theory]
    [InlineData("irs-refund", true, "base", null)]
    [InlineData("blue-harbor", true, "extra", null)]
    [InlineData("smith-tax", false, null, null)]
    [InlineData("ab", false, null, "TenantDomain.SlugLength")]
    public async Task Checking_a_name_says_which_list_blocks_it(
        string slug,
        bool reserved,
        string? source,
        string? error
    )
    {
        var result = await CheckReservedSubdomainHandler.Handle(
            new CheckReservedSubdomainQuery(slug),
            new FakeReservedSubdomains("blue-harbor"),
            CancellationToken.None
        );

        Assert.Equal(reserved, result.Reserved);
        Assert.Equal(source, result.Source);
        Assert.Equal(error, result.FormatError);
    }

    // La consola dice el motivo: la regla de la lista base o el nombre extra con su motivo.
    [Fact]
    public async Task Checking_explains_the_built_in_rule_or_the_extra_entry()
    {
        var reserved = new FakeReservedSubdomains("blue-harbor");

        var builtIn = await CheckReservedSubdomainHandler.Handle(
            new CheckReservedSubdomainQuery("rivera-irs-help"),
            reserved,
            CancellationToken.None
        );
        var extra = await CheckReservedSubdomainHandler.Handle(
            new CheckReservedSubdomainQuery("blue-harb0r"),
            reserved,
            CancellationToken.None
        );
        var free = await CheckReservedSubdomainHandler.Handle(
            new CheckReservedSubdomainQuery("rivera-tax"),
            reserved,
            CancellationToken.None
        );

        Assert.Equal(new ReservedSubdomainMatchView("Token", null, "irs", null), builtIn.Match);
        Assert.Equal(
            new ReservedSubdomainMatchView("Extra", null, "blue-harbor", "Reserved for this test."),
            extra.Match
        );
        Assert.Null(free.Match);
    }

    [Fact]
    public void The_built_in_catalog_lists_each_category_with_its_names_and_the_rules()
    {
        var catalog = BuiltInReservedSubdomains.Build();

        Assert.Equal(7, catalog.Categories.Count);
        Assert.Equal(ReservedSubdomainNames.BaseCount, catalog.Categories.Sum(category => category.Names.Count));
        Assert.Contains("irs", catalog.Categories.Single(category => category.Key == "Government").Names);
        Assert.Contains("paypal", catalog.Rules.Brands);
        Assert.Contains("{state}tax", catalog.Rules.StatePatterns);
    }

    [Fact]
    public async Task Listing_returns_the_base_size_and_the_extra_names()
    {
        var result = await ListReservedSubdomainsHandler.Handle(
            new ListReservedSubdomainsQuery(),
            new FakeReservedSubdomains("blue-harbor"),
            CancellationToken.None
        );

        Assert.True(result.BaseCount > 1000);
        Assert.Equal("blue-harbor", Assert.Single(result.Extra).Slug);
    }
}
