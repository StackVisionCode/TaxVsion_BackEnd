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
            null!,
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Platform.ModeRequiresOwner", result.Error.Code);
    }
}
