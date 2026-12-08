using BuildingBlocks.Persistence;
using TaxVision.Notification.Application.Push.Commands;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>Alta de dispositivos que suenan con la app cerrada.</summary>
public sealed class RegisterPushDeviceTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private readonly InMemoryPushDevices _devices = new();

    // Si alguien vuelve a una versión vieja de la app, recupera el aviso normal.
    [Fact]
    public async Task Each_registration_says_whether_the_app_rings()
    {
        await RegisterAsync(PushPlatform.Fcm, "android", ringsCalls: true);
        Assert.True(Assert.Single(_devices.All).RingsCalls);

        await RegisterAsync(PushPlatform.Fcm, "android", ringsCalls: false);
        Assert.False(Assert.Single(_devices.All).RingsCalls);
    }

    // El token va en la ruta de APNs.
    [Theory]
    [InlineData("a1b2C3", true)]
    [InlineData("../other", false)]
    [InlineData("zz", false)]
    [InlineData(" ", false)]
    public async Task A_voip_token_must_be_hexadecimal(string token, bool accepted)
    {
        Assert.Equal(accepted, await RegisterAsync(PushPlatform.ApnsVoip, token, ringsCalls: false));
        Assert.Equal(accepted ? 1 : 0, _devices.All.Count);
    }

    private async Task<bool> RegisterAsync(PushPlatform platform, string token, bool ringsCalls) =>
        (
            await RegisterPushDeviceTokenHandler.Handle(
                new(TenantId, UserId, platform, token, DeviceId: null, RingsCalls: ringsCalls),
                _devices,
                new NoOpUnitOfWork(),
                TimeProvider.System,
                default
            )
        ).IsSuccess;

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }
}
