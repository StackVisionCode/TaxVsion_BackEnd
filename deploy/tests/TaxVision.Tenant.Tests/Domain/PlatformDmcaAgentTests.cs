using BuildingBlocks.Results;
using TaxVision.Tenant.Domain.Platform;

namespace TaxVision.Tenant.Tests.Domain;

/// <summary>D-77: agente DMCA de la plataforma; la página /dmca se publica solo con nombre, dirección y correo.</summary>
public sealed class PlatformDmcaAgentTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private static PlatformSettings Valid() =>
        PlatformSettings
            .Create(
                "TaxOffix",
                "TaxOffix LLC",
                "taxoffix.io",
                "api.taxoffix.io",
                "support@taxoffix.io",
                "sales@taxoffix.io",
                Now
            )
            .Value;

    private static PlatformDmcaAgent Agent(
        string? name = " Jane Doe ",
        string? address = "7901 4th St N, Suite 300, St. Petersburg, FL 33702",
        string? email = "Copyright@TaxOffix.io",
        string? phone = "(728) 215-0020"
    ) => PlatformDmcaAgent.Create(name, address, email, phone).Value;

    private static Result<bool> UpdateWith(PlatformSettings settings, PlatformDmcaAgent? agent, Guid? actor = null) =>
        settings.Update(
            "TaxOffix",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "support@taxoffix.io",
            "sales@taxoffix.io",
            actor ?? Guid.NewGuid(),
            Now,
            dmcaAgent: agent
        );

    [Fact]
    public void Create_trims_and_lowercases_the_email()
    {
        var agent = Agent();

        Assert.Equal("Jane Doe", agent.Name);
        Assert.Equal("7901 4th St N, Suite 300, St. Petersburg, FL 33702", agent.Address);
        Assert.Equal("copyright@taxoffix.io", agent.Email);
        Assert.Equal("(728) 215-0020", agent.Phone);
        Assert.True(agent.IsComplete);
    }

    [Fact]
    public void Everything_is_optional_and_an_empty_agent_is_not_complete()
    {
        var agent = PlatformDmcaAgent.Create(" ", "", null, null);

        Assert.True(agent.IsSuccess);
        Assert.Null(agent.Value.Name);
        Assert.Null(agent.Value.Address);
        Assert.Null(agent.Value.Email);
        Assert.Null(agent.Value.Phone);
        Assert.False(agent.Value.IsComplete);
    }

    [Fact]
    public void The_phone_is_not_needed_to_be_complete()
    {
        Assert.True(Agent(phone: null).IsComplete);
        Assert.False(Agent(address: null).IsComplete);
        Assert.False(Agent(email: null).IsComplete);
        Assert.False(Agent(name: null).IsComplete);
    }

    [Theory]
    [InlineData("copyright")]
    [InlineData("copyright@")]
    [InlineData("@taxoffix.io")]
    public void An_invalid_email_is_rejected(string email)
    {
        var agent = PlatformDmcaAgent.Create("Jane Doe", "Somewhere 1", email, null);

        Assert.True(agent.IsFailure);
        Assert.Equal("PlatformSettings.DmcaAgentEmail", agent.Error.Code);
    }

    [Fact]
    public void Values_that_are_too_long_are_rejected()
    {
        var name = PlatformDmcaAgent.Create(new string('a', PlatformDmcaAgent.MaxNameLength + 1), null, null, null);
        var address = PlatformDmcaAgent.Create(
            null,
            new string('a', PlatformDmcaAgent.MaxAddressLength + 1),
            null,
            null
        );
        var phone = PlatformDmcaAgent.Create(null, null, null, new string('1', PlatformDmcaAgent.MaxPhoneLength + 1));

        Assert.Equal("PlatformSettings.DmcaAgentName", name.Error.Code);
        Assert.Equal("PlatformSettings.DmcaAgentAddress", address.Error.Code);
        Assert.Equal("PlatformSettings.DmcaAgentPhone", phone.Error.Code);
    }

    [Fact]
    public void Update_with_an_agent_stores_it_and_bumps_the_version()
    {
        var settings = Valid();

        var changed = UpdateWith(settings, Agent());

        Assert.True(changed.Value);
        Assert.Equal(2, settings.Version);
        Assert.Equal("Jane Doe", settings.DmcaAgentName);
        Assert.Equal("copyright@taxoffix.io", settings.DmcaAgentEmail);
        Assert.Equal(Agent(), settings.DmcaAgent);
    }

    [Fact]
    public void Update_without_an_agent_keeps_the_current_one()
    {
        var settings = Valid();
        UpdateWith(settings, Agent());

        UpdateWith(settings, null);

        Assert.Equal("Jane Doe", settings.DmcaAgentName);
        Assert.Equal("(728) 215-0020", settings.DmcaAgentPhone);
    }

    [Fact]
    public void Update_with_the_same_agent_changes_nothing()
    {
        var settings = Valid();
        var actor = Guid.NewGuid();
        UpdateWith(settings, Agent(), actor);

        var changed = UpdateWith(settings, Agent(), actor);

        Assert.False(changed.Value);
        Assert.Equal(2, settings.Version);
    }
}
