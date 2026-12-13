using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.AuthorizationMode;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Application;

public sealed class PlatformAuthorizationModeOwnerTests
{
    // Pasar a Legacy abre todo a todos los operadores: solo un Owner cambia el modo.
    [Fact]
    public async Task Only_an_owner_changes_the_authorization_mode()
    {
        var result = await ChangePlatformAuthorizationModeHandler.Handle(
            new ChangePlatformAuthorizationModeCommand(
                Guid.NewGuid(),
                PlatformAuthorizationMode.Legacy,
                null,
                "Open everything for a moment"
            ),
            null!,
            NoPlatformOwners.Instance,
            null!,
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            Options.Create(new PlatformAuditOptions { Enabled = true }),
            Options.Create(new PlatformAuthorizationModeOptions()),
            null!,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Platform.ModeRequiresOwner", result.Error.Code);
    }

    // F3-02 (PC-01): en producción nadie, ni un Owner, abre el modo Legacy (global ni por servicio).
    [Theory]
    [InlineData(PlatformAuthorizationMode.Legacy, PlatformAuthorizationMode.Enforce)]
    [InlineData(PlatformAuthorizationMode.Enforce, PlatformAuthorizationMode.Legacy)]
    public async Task Production_never_accepts_the_legacy_mode(
        PlatformAuthorizationMode global,
        PlatformAuthorizationMode service
    )
    {
        var owner = Guid.NewGuid();

        var result = await ChangePlatformAuthorizationModeHandler.Handle(
            new ChangePlatformAuthorizationModeCommand(
                owner,
                global,
                new Dictionary<string, PlatformAuthorizationMode> { ["TaxVision.Tasks.Api"] = service },
                "Open everything for a moment"
            ),
            null!,
            new FixedPlatformOwners(owner),
            null!,
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            Options.Create(new PlatformAuditOptions { Enabled = true }),
            Options.Create(new PlatformAuthorizationModeOptions { AllowLegacy = false }),
            null!,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Platform.LegacyModeNotAllowed", result.Error.Code);
    }
}
